using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Npgsql;

// sparkCAD package upload (docs/SPEC.md V2; docs/DECISIONS.md V-003, V-006, V-012, V-013).
// The drawing tool's package is the hand-over JSON v2 (sr-drawing-pack docs/engine/handover-schema.md)
// plus the files it lists, one made item per package. Everything is checked before anything is
// stored, and a refused package leaves no item, file, link or BOM row behind.
static class PackageEndpoints
{
    // Roles the hand-over lists (schema "files[].role"). "handover" is the stored JSON itself and
    // is never listed in it.
    private static readonly string[] FileRoles =
        ["step", "step_ap242", "bom_json", "drawing_pdf", "drawing_dxf", "drawing_source", "glb", "parts_list", "nc", "gcode"];

    private static readonly string[] ChildSources = ["made", "bought", "customer"];
    private static readonly Regex Sha256Regex = new("^[0-9a-fA-F]{64}$", RegexOptions.CultureInvariant);
    private const int MaxNameLength = 200;

    private sealed record ListedFile(string Role, string Name, string Sha256, string? MadeFrom);
    private sealed record ListedChild(string PartNumber, int Quantity, string Source, string Description);
    private sealed record Handover(
        string PartNumber, string Kind, string Description, string StepSha256,
        List<ListedFile> Files, List<ListedChild> Children);
    private sealed record Unknown(string PartNumber, int Quantity, string Reason);
    private sealed record Linked(Guid ItemId, string PartNumber, int Quantity);

    public static void MapPackageEndpoints(this WebApplication app, string connectionString, StorageSettings storage, UploadPolicy uploads)
    {
        // POST /api/packages   multipart/form-data
        //   handover   the <part number>.sparkcad.json file (required)
        //   files      every file the hand-over lists, one form part each, named as listed (required)
        //   projectId  optional; the project a NEW item is created in
        // Creates the made item for the hand-over's part number (the number must have been reserved,
        // V1) or, when the item exists, replaces its package.
        app.MapPost("/api/packages", async (HttpRequest request, HttpContext ctx) =>
        {
            if (!request.HasFormContentType)
                return Results.BadRequest("Expected multipart/form-data.");

            var form = await request.ReadFormAsync();
            var handoverFile = form.Files.GetFile("handover");
            if (handoverFile is null || handoverFile.Length == 0)
                return Results.BadRequest("No hand-over JSON in the 'handover' field.");

            var (handover, refusal) = await ParseHandoverAsync(handoverFile);
            if (handover is null)
                return refusal!;

            var uploaded = form.Files.GetFiles("files").ToList();
            if (MatchUploads(handover, uploaded) is { } mismatch)
                return mismatch;
            foreach (var file in uploaded.Append(handoverFile))
                if (uploads.Check(file) is { } refused)
                    return refused;
            if (await VerifyHashesAsync(handover, uploaded) is { } badHash)
                return badHash;

            Guid? requestedProjectId = null;
            var projectField = form["projectId"].ToString();
            if (projectField != "")
            {
                if (!Guid.TryParse(projectField, out var parsed))
                    return Results.BadRequest("Field 'projectId' is not a valid id.");
                requestedProjectId = parsed;
            }

            var user = (CurrentUser)ctx.Items["CurrentUser"]!;
            await using var conn = new NpgsqlConnection(connectionString);
            await conn.OpenAsync();

            var existing = await FindItemAsync(conn, handover.PartNumber);
            if (existing is not null)
            {
                if (!await ItemEndpoints.HasProjectAccessAsync(conn, ctx, existing.ProjectId))
                    return ItemEndpoints.ProjectAccessForbidden();
                if (PartNumbers.KindMismatch(existing.ItemType, handover.Kind, handover.PartNumber) is { } kindMismatch)
                    return Results.BadRequest(kindMismatch);
                if (ItemEndpoints.IsLocked(existing.ItemType, existing.Status))
                    return Results.BadRequest("A package can only be saved while the item is In progress.");
                if (!ItemEndpoints.CanEditOwnerLocked(user.Id, existing.OwnerId, existing.OwnerLocked))
                    return ItemEndpoints.OwnerLockedForbidden();
            }
            else
            {
                if (requestedProjectId is not null)
                {
                    await using var projectCmd = new NpgsqlCommand("SELECT 1 FROM projects WHERE id = @id;", conn);
                    projectCmd.Parameters.AddWithValue("id", requestedProjectId.Value);
                    if (await projectCmd.ExecuteScalarAsync() is null)
                        return Results.NotFound("The project does not exist.");
                }
                if (!await ItemEndpoints.HasProjectAccessAsync(conn, ctx, requestedProjectId))
                    return ItemEndpoints.ProjectAccessForbidden();
            }

            var written = new List<string>();
            var committed = false;
            try
            {
                await using var tx = await conn.BeginTransactionAsync();
                await using (var lockCmd = new NpgsqlCommand("SELECT pg_advisory_xact_lock(@key);", conn, tx))
                {
                    lockCmd.Parameters.AddWithValue("key", StructureEndpoints.StructureLockKey);
                    await lockCmd.ExecuteNonQueryAsync();
                }

                Guid itemId;
                Guid? itemProjectId;
                int? revision;
                bool created = existing is null;
                if (existing is null)
                {
                    itemId = Guid.NewGuid();
                    itemProjectId = requestedProjectId;
                    revision = 1;
                    try
                    {
                        await InsertItemAsync(conn, tx, itemId, itemProjectId, handover, user.Id);
                    }
                    catch (PostgresException ex) when (PartNumbers.RefusalFor(ex, handover.PartNumber) is { } itemRefusal)
                    {
                        return itemRefusal;
                    }
                }
                else
                {
                    itemId = existing.Id;
                    itemProjectId = existing.ProjectId;
                    revision = existing.RevisionNumber;
                    await using var updateCmd = new NpgsqlCommand(
                        "UPDATE items SET step_sha256 = @step, modified_at = now() WHERE id = @id;", conn, tx);
                    updateCmd.Parameters.AddWithValue("step", handover.StepSha256.ToLowerInvariant());
                    updateCmd.Parameters.AddWithValue("id", itemId);
                    await updateCmd.ExecuteNonQueryAsync();
                }

                var (contains, unknown, linkRefusal) = await ReplaceLinksAsync(conn, tx, ctx, itemId, itemProjectId, handover);
                if (linkRefusal is not null)
                    return linkRefusal;

                var oldPaths = await DeleteOldPackageFilesAsync(conn, tx, itemId, user.Id);
                await StoreFilesAsync(conn, tx, storage, itemId, revision, user.Id, handover, handoverFile, uploaded, written);
                await ReplaceBomRowsAsync(conn, tx, itemId, handover, unknown);

                await tx.CommitAsync();
                committed = true;

                foreach (var path in oldPaths)
                    try { File.Delete(path); } catch (IOException) { /* an orphan in storage does not undo the package */ }

                var result = new
                {
                    itemId,
                    partNumber = handover.PartNumber,
                    created,
                    files = handover.Files.Count + 1,
                    contains = contains.Select(c => new { itemId = c.ItemId, partNumber = c.PartNumber, quantity = c.Quantity }),
                    unknownChildren = unknown.Select(u => new { partNumber = u.PartNumber, quantity = u.Quantity, reason = u.Reason }),
                };
                return created ? Results.Created($"/api/items/{itemId}/package", result) : Results.Ok(result);
            }
            finally
            {
                if (!committed)
                    foreach (var path in written)
                        try { File.Delete(path); } catch (IOException) { /* nothing was committed that points at it */ }
            }
        });

        // GET /api/items/{id}/package - what the last package stored: fingerprint, files by role,
        // contains links, BOM rows (bought, customer) and made children the vault has no item for.
        // Open to every signed-in user, like the other item reads.
        app.MapGet("/api/items/{itemId:guid}/package", async (Guid itemId) =>
        {
            await using var conn = new NpgsqlConnection(connectionString);
            await conn.OpenAsync();

            string? partNumber;
            string? stepSha256;
            await using (var itemCmd = new NpgsqlCommand("SELECT part_number, step_sha256 FROM items WHERE id = @id;", conn))
            {
                itemCmd.Parameters.AddWithValue("id", itemId);
                await using var reader = await itemCmd.ExecuteReaderAsync();
                if (!await reader.ReadAsync())
                    return Results.NotFound();
                partNumber = reader.IsDBNull(0) ? null : reader.GetString(0);
                stepSha256 = reader.IsDBNull(1) ? null : reader.GetString(1);
            }

            var files = new List<object>();
            await using (var fileCmd = new NpgsqlCommand(
                """
                SELECT id, package_role, file_name, file_hash, made_from, file_size
                FROM item_attachments
                WHERE item_id = @id AND package_role IS NOT NULL
                ORDER BY package_role, file_name;
                """, conn))
            {
                fileCmd.Parameters.AddWithValue("id", itemId);
                await using var reader = await fileCmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                    files.Add(new
                    {
                        id = reader.GetGuid(0),
                        role = reader.GetString(1),
                        name = reader.GetString(2),
                        sha256 = reader.IsDBNull(3) ? null : reader.GetString(3).ToLowerInvariant(),
                        madeFrom = reader.IsDBNull(4) ? null : reader.GetString(4),
                        size = reader.IsDBNull(5) ? (long?)null : reader.GetInt64(5),
                    });
            }

            var contains = new List<object>();
            await using (var linkCmd = new NpgsqlCommand(
                """
                SELECT c.id, c.part_number, r.quantity, r.from_package
                FROM item_relations r JOIN items c ON c.id = r.child_id
                WHERE r.parent_id = @id
                ORDER BY r.position;
                """, conn))
            {
                linkCmd.Parameters.AddWithValue("id", itemId);
                await using var reader = await linkCmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                    contains.Add(new
                    {
                        itemId = reader.GetGuid(0),
                        partNumber = reader.IsDBNull(1) ? null : reader.GetString(1),
                        quantity = reader.IsDBNull(2) ? 1m : reader.GetDecimal(2),
                        fromPackage = reader.GetBoolean(3),
                    });
            }

            var bomRows = new List<object>();
            var unknownChildren = new List<object>();
            await using (var rowCmd = new NpgsqlCommand(
                "SELECT part_number, quantity, source, description FROM item_bom_rows WHERE item_id = @id ORDER BY position;", conn))
            {
                rowCmd.Parameters.AddWithValue("id", itemId);
                await using var reader = await rowCmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    var source = reader.GetString(2);
                    if (source == "made")
                        unknownChildren.Add(new { partNumber = reader.GetString(0), quantity = reader.GetInt32(1) });
                    else
                        bomRows.Add(new
                        {
                            partNumber = reader.GetString(0),
                            quantity = reader.GetInt32(1),
                            source,
                            description = reader.GetString(3),
                        });
                }
            }

            return Results.Ok(new { partNumber, stepSha256, files, contains, bomRows, unknownChildren });
        });
    }

    // ---- Reading and checking the hand-over -------------------------------------------------

    private static async Task<(Handover? Handover, IResult? Refusal)> ParseHandoverAsync(IFormFile file)
    {
        JsonDocument doc;
        try
        {
            await using var stream = file.OpenReadStream();
            doc = await JsonDocument.ParseAsync(stream);
        }
        catch (JsonException)
        {
            return (null, Results.BadRequest("The hand-over is not valid JSON."));
        }

        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return (null, Results.BadRequest("The hand-over must be a JSON object."));

            if (Str(root, "schema") != "sparkcad-handover" || !root.TryGetProperty("schema_version", out var version)
                || version.ValueKind != JsonValueKind.Number || !version.TryGetInt32(out var v) || v != 2)
                return (null, Results.BadRequest("Unsupported hand-over: schema must be 'sparkcad-handover' with schema_version 2."));

            var reasons = root.TryGetProperty("draft_reasons", out var r) && r.ValueKind == JsonValueKind.Array
                ? r.EnumerateArray().Select(x => x.ToString()).Where(x => x != "").ToList()
                : [];
            if (Str(root, "status") != "ready" || reasons.Count > 0)
                return (null, Results.BadRequest(
                    "A draft cannot be saved to the vault" + (reasons.Count > 0 ? $": {string.Join("; ", reasons)}." : ".")));

            var partNumber = Str(root, "part_number") ?? "";
            if (!PartNumbers.IsWellFormed(partNumber))
                return (null, Results.BadRequest($"part_number '{partNumber}' is not a vault part number (PRT, SUB, ASY, CBL or WIR, then four digits)."));

            var kind = Str(root, "kind");
            if (kind is null)
                return (null, Results.BadRequest("The hand-over has no kind: only a made item can be saved to the vault."));
            if (kind != partNumber[..3])
                return (null, Results.BadRequest($"Kind {kind} does not match part number {partNumber}."));

            var stepSha = Str(root, "step_sha256") ?? "";
            if (!Sha256Regex.IsMatch(stepSha))
                return (null, Results.BadRequest("step_sha256 must be a sha256 in hex."));

            if (!root.TryGetProperty("files", out var filesEl) || filesEl.ValueKind != JsonValueKind.Array)
                return (null, Results.BadRequest("The hand-over has no files list."));

            var files = new List<ListedFile>();
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var f in filesEl.EnumerateArray())
            {
                if (f.ValueKind != JsonValueKind.Object)
                    return (null, Results.BadRequest("Every entry of files must be an object."));
                var role = Str(f, "role") ?? "";
                if (!FileRoles.Contains(role))
                    return (null, Results.BadRequest($"Unknown file role '{role}'. Allowed: {string.Join(", ", FileRoles)}."));
                var name = Str(f, "name") ?? "";
                if (!IsSafeFileName(name))
                    return (null, Results.BadRequest($"File name '{name}' is not allowed: use a plain file name."));
                if (!names.Add(name))
                    return (null, Results.BadRequest($"Two files are named '{name}'."));
                var sha = Str(f, "sha256") ?? "";
                if (!Sha256Regex.IsMatch(sha))
                    return (null, Results.BadRequest($"File '{name}' has no valid sha256."));
                var madeFrom = Str(f, "made_from");
                if (madeFrom is not null && !Sha256Regex.IsMatch(madeFrom))
                    return (null, Results.BadRequest($"File '{name}' has an invalid made_from."));
                files.Add(new ListedFile(role, name, sha, madeFrom));
            }

            var steps = files.Where(f => f.Role == "step").ToList();
            if (steps.Count != 1)
                return (null, Results.BadRequest("The package needs exactly one step file (the fingerprinted STEP)."));
            if (files.Count(f => f.Role == "step_ap242") > 1)
                return (null, Results.BadRequest("step_ap242 may be listed only once."));
            if (!string.Equals(steps[0].Sha256, stepSha, StringComparison.OrdinalIgnoreCase))
                return (null, Results.BadRequest("step_sha256 does not match the sha256 of the step file."));
            foreach (var f in files.Where(f => f.Role != "step"))
                if (!string.Equals(f.MadeFrom, stepSha, StringComparison.OrdinalIgnoreCase))
                    return (null, Results.BadRequest($"File '{f.Name}' was not made from the step file: its made_from differs from step_sha256."));

            var children = new List<ListedChild>();
            if (root.TryGetProperty("children", out var childrenEl) && childrenEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var c in childrenEl.EnumerateArray())
                {
                    if (c.ValueKind != JsonValueKind.Object)
                        return (null, Results.BadRequest("Every entry of children must be an object."));
                    var source = Str(c, "source") ?? "";
                    if (!ChildSources.Contains(source))
                        return (null, Results.BadRequest($"Child source must be one of {string.Join(", ", ChildSources)}."));
                    if (!c.TryGetProperty("qty", out var qtyEl) || qtyEl.ValueKind != JsonValueKind.Number
                        || !qtyEl.TryGetInt32(out var qty) || qty < 1)
                        return (null, Results.BadRequest("Child qty must be a whole number of 1 or more."));
                    children.Add(new ListedChild(Str(c, "part_number") ?? "", qty, source, Str(c, "description") ?? ""));
                }
            }

            return (new Handover(partNumber, kind, (Str(root, "description") ?? "").Trim(), stepSha, files, children), null);
        }
    }

    private static string? Str(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var el) && el.ValueKind == JsonValueKind.String ? el.GetString() : null;

    private static bool IsSafeFileName(string name) =>
        name.Length is > 0 and <= MaxNameLength
        && name is not ("." or "..")
        && name.IndexOfAny(['/', '\\', ':']) < 0
        && !name.Any(char.IsControl)
        && name == name.Trim();

    // The uploaded parts must be exactly the files the hand-over lists.
    private static IResult? MatchUploads(Handover handover, List<IFormFile> uploaded)
    {
        var uploadedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in uploaded)
        {
            if (!uploadedNames.Add(file.FileName))
                return Results.BadRequest($"File '{file.FileName}' was uploaded twice.");
        }
        foreach (var listed in handover.Files)
            if (!uploadedNames.Contains(listed.Name))
                return Results.BadRequest($"File '{listed.Name}' is listed in the hand-over but missing from the upload.");
        var listedNames = handover.Files.Select(f => f.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var name in uploadedNames)
            if (!listedNames.Contains(name))
                return Results.BadRequest($"File '{name}' was uploaded but is not listed in the hand-over.");
        return null;
    }

    private static async Task<IResult?> VerifyHashesAsync(Handover handover, List<IFormFile> uploaded)
    {
        foreach (var listed in handover.Files)
        {
            var file = uploaded.First(u => string.Equals(u.FileName, listed.Name, StringComparison.OrdinalIgnoreCase));
            await using var stream = file.OpenReadStream();
            var actual = Convert.ToHexString(await SHA256.HashDataAsync(stream));
            if (!string.Equals(actual, listed.Sha256, StringComparison.OrdinalIgnoreCase))
                return Results.BadRequest($"The sha256 of '{listed.Name}' does not match the hand-over.");
        }
        return null;
    }

    // ---- Writing -----------------------------------------------------------------------------

    private sealed record ExistingItem(
        Guid Id, string ItemType, string? Status, Guid? OwnerId, bool OwnerLocked, Guid? ProjectId, int? RevisionNumber);

    private static async Task<ExistingItem?> FindItemAsync(NpgsqlConnection conn, string partNumber)
    {
        await using var cmd = new NpgsqlCommand(
            "SELECT id, item_type, status, owner_id, owner_locked, project_id, revision_number FROM items WHERE part_number = @p;", conn);
        cmd.Parameters.AddWithValue("p", partNumber);
        await using var reader = await cmd.ExecuteReaderAsync();
        if (!await reader.ReadAsync())
            return null;
        return new ExistingItem(
            reader.GetGuid(0), reader.GetString(1),
            reader.IsDBNull(2) ? null : reader.GetString(2),
            reader.IsDBNull(3) ? null : reader.GetGuid(3),
            reader.GetBoolean(4),
            reader.IsDBNull(5) ? null : reader.GetGuid(5),
            reader.IsDBNull(6) ? null : reader.GetInt32(6));
    }

    private static async Task InsertItemAsync(
        NpgsqlConnection conn, NpgsqlTransaction tx, Guid itemId, Guid? projectId, Handover handover, Guid userId)
    {
        const string sql = """
            INSERT INTO items (id, project_id, item_type, file_name, properties, item_number, item_number_digits,
                               item_number_with_name, status, revision_number, modified_at, root_position,
                               owner_id, owner_locked, created_by, show_in_tree, part_number, step_sha256)
            VALUES (
                @id, @projectId, @itemType, @name, '{}'::jsonb, nextval('item_number_seq'),
                NULLIF((SELECT item_number_digits FROM system_state WHERE id), 0),
                (SELECT item_number_with_name FROM system_state WHERE id),
                'w_pracy', 1, now(),
                COALESCE((SELECT MAX(root_position) FROM items WHERE project_id = @projectId), 0) + 1,
                @userId, true, @userId, true, @partNumber, @step
            );
            """;
        var itemType = handover.Kind is "SUB" or "ASY" ? "assembly" : "part";
        var name = handover.Description != "" ? handover.Description : handover.PartNumber;
        await using var cmd = new NpgsqlCommand(sql, conn, tx);
        cmd.Parameters.AddWithValue("id", itemId);
        cmd.Parameters.AddWithValue("projectId", (object?)projectId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("itemType", itemType);
        cmd.Parameters.AddWithValue("name", name.Length > MaxNameLength ? name[..MaxNameLength] : name);
        cmd.Parameters.AddWithValue("userId", userId);
        cmd.Parameters.AddWithValue("partNumber", handover.PartNumber);
        cmd.Parameters.AddWithValue("step", handover.StepSha256.ToLowerInvariant());
        await cmd.ExecuteNonQueryAsync();
    }

    // Made children that have a vault item become "contains" links of this package; the rest are
    // returned as unknown. Links written by an earlier package are replaced; links made by hand stay.
    private static async Task<(List<Linked> Contains, List<Unknown> Unknown, IResult? Refusal)> ReplaceLinksAsync(
        NpgsqlConnection conn, NpgsqlTransaction tx, HttpContext ctx, Guid parentId, Guid? parentProjectId, Handover handover)
    {
        var contains = new List<Linked>();
        var unknown = new List<Unknown>();
        var made = handover.Children.Where(c => c.Source == "made")
            .GroupBy(c => c.PartNumber)
            .Select(g => (PartNumber: g.Key, Quantity: g.Sum(c => c.Quantity)))
            .ToList();

        foreach (var (childNumber, quantity) in made)
        {
            if (childNumber == handover.PartNumber)
                return ([], [], Results.BadRequest($"{handover.PartNumber} cannot contain itself."));
            if (!PartNumbers.IsWellFormed(childNumber))
            {
                unknown.Add(new Unknown(childNumber, quantity, "not a vault part number"));
                continue;
            }

            Guid childId;
            Guid? childProjectId;
            await using (var findCmd = new NpgsqlCommand("SELECT id, project_id FROM items WHERE part_number = @p;", conn, tx))
            {
                findCmd.Parameters.AddWithValue("p", childNumber);
                await using var reader = await findCmd.ExecuteReaderAsync();
                if (!await reader.ReadAsync())
                {
                    unknown.Add(new Unknown(childNumber, quantity, "no vault item yet"));
                    continue;
                }
                childId = reader.GetGuid(0);
                childProjectId = reader.IsDBNull(1) ? null : reader.GetGuid(1);
            }

            if (!await ItemEndpoints.HasProjectAccessAsync(conn, ctx, childProjectId))
                return ([], [], ItemEndpoints.ProjectAccessForbidden());

            await using (var cycleCmd = new NpgsqlCommand(
                """
                WITH RECURSIVE descendants AS (
                    SELECT child_id FROM item_relations WHERE parent_id = @childId
                    UNION
                    SELECT ir.child_id FROM item_relations ir JOIN descendants d ON ir.parent_id = d.child_id
                )
                SELECT 1 FROM descendants WHERE child_id = @parentId;
                """, conn, tx))
            {
                cycleCmd.Parameters.AddWithValue("childId", childId);
                cycleCmd.Parameters.AddWithValue("parentId", parentId);
                if (await cycleCmd.ExecuteScalarAsync() is not null)
                    return ([], [], Results.BadRequest(
                        $"Cannot add {childNumber} to {handover.PartNumber}: it would make {handover.PartNumber} contain itself."));
            }

            contains.Add(new Linked(childId, childNumber, quantity));
        }

        await using (var clearCmd = new NpgsqlCommand(
            "DELETE FROM item_relations WHERE parent_id = @p AND from_package;", conn, tx))
        {
            clearCmd.Parameters.AddWithValue("p", parentId);
            await clearCmd.ExecuteNonQueryAsync();
        }

        foreach (var link in contains)
        {
            await using (var linkCmd = new NpgsqlCommand(
                """
                INSERT INTO item_relations (parent_id, child_id, quantity, position, from_package)
                VALUES (@parentId, @childId, @quantity,
                        COALESCE((SELECT MAX(position) FROM item_relations WHERE parent_id = @parentId), 0) + 1, true)
                ON CONFLICT (parent_id, child_id) DO UPDATE SET quantity = EXCLUDED.quantity, from_package = true;
                """, conn, tx))
            {
                linkCmd.Parameters.AddWithValue("parentId", parentId);
                linkCmd.Parameters.AddWithValue("childId", link.ItemId);
                linkCmd.Parameters.AddWithValue("quantity", (decimal)link.Quantity);
                await linkCmd.ExecuteNonQueryAsync();
            }

            if (parentProjectId is Guid projectId)
            {
                await using var adoptCmd = new NpgsqlCommand(
                    """
                    WITH RECURSIVE subtree AS (
                        SELECT @childId AS id
                        UNION
                        SELECT ir.child_id FROM item_relations ir JOIN subtree s ON ir.parent_id = s.id
                    )
                    UPDATE items SET project_id = @projectId, show_in_tree = false
                    WHERE id IN (SELECT id FROM subtree) AND project_id IS NULL;
                    """, conn, tx);
                adoptCmd.Parameters.AddWithValue("childId", link.ItemId);
                adoptCmd.Parameters.AddWithValue("projectId", projectId);
                await adoptCmd.ExecuteNonQueryAsync();
            }
        }

        return (contains, unknown, null);
    }

    // The new package replaces the earlier package's files and the STEP and PDF preview slots
    // (V-013); the rows go now, the stored files after the commit.
    private static async Task<List<string>> DeleteOldPackageFilesAsync(
        NpgsqlConnection conn, NpgsqlTransaction tx, Guid itemId, Guid userId)
    {
        var old = new List<(string FileName, string FilePath)>();
        await using (var cmd = new NpgsqlCommand(
            """
            DELETE FROM item_attachments
            WHERE item_id = @itemId AND (package_role IS NOT NULL OR preview_role IN ('pdf', 'step', 'image'))
            RETURNING file_name, file_path;
            """, conn, tx))
        {
            cmd.Parameters.AddWithValue("itemId", itemId);
            await using var reader = await cmd.ExecuteReaderAsync();
            while (await reader.ReadAsync())
                old.Add((reader.GetString(0), reader.GetString(1)));
        }

        foreach (var (fileName, _) in old)
            await LogHistoryAsync(conn, tx, itemId, fileName, "removed", userId);
        return old.Select(o => o.FilePath).Distinct().ToList();
    }

    private static async Task StoreFilesAsync(
        NpgsqlConnection conn, NpgsqlTransaction tx, StorageSettings storage, Guid itemId, int? revision, Guid userId,
        Handover handover, IFormFile handoverFile, List<IFormFile> uploaded, List<string> written)
    {
        var directory = Path.Combine(storage.Path, "attachments", itemId.ToString());
        Directory.CreateDirectory(directory);

        var entries = handover.Files
            .Select(f => (Role: f.Role, Name: f.Name, Sha: f.Sha256, MadeFrom: (string?)f.MadeFrom,
                File: uploaded.First(u => string.Equals(u.FileName, f.Name, StringComparison.OrdinalIgnoreCase))))
            .Append((Role: "handover", Name: handoverFile.FileName, Sha: "", MadeFrom: (string?)null, File: handoverFile))
            .ToList();

        var pdfSlotTaken = false;
        foreach (var entry in entries)
        {
            var attachmentId = Guid.NewGuid();
            var storedPath = Path.Combine(directory, $"{attachmentId}{Path.GetExtension(entry.Name)}");
            written.Add(storedPath);
            await using (var stream = File.Create(storedPath))
                await entry.File.CopyToAsync(stream);

            string hash;
            await using (var read = File.OpenRead(storedPath))
                hash = Convert.ToHexString(await SHA256.HashDataAsync(read));

            string? previewRole = entry.Role switch
            {
                "step" => "step",
                "drawing_pdf" when !pdfSlotTaken => "pdf",
                _ => null,
            };
            if (previewRole == "pdf")
                pdfSlotTaken = true;

            await using (var insertCmd = new NpgsqlCommand(
                """
                INSERT INTO item_attachments (id, item_id, file_name, file_path, file_hash, file_size, uploaded_at,
                                              uploaded_by, preview_role, revision_number, package_role, made_from)
                VALUES (@id, @itemId, @fileName, @filePath, @hash, @size, now(), @userId, @previewRole, @revision, @role, @madeFrom);
                """, conn, tx))
            {
                insertCmd.Parameters.AddWithValue("id", attachmentId);
                insertCmd.Parameters.AddWithValue("itemId", itemId);
                insertCmd.Parameters.AddWithValue("fileName", entry.Name);
                insertCmd.Parameters.AddWithValue("filePath", storedPath);
                insertCmd.Parameters.AddWithValue("hash", hash);
                insertCmd.Parameters.AddWithValue("size", entry.File.Length);
                insertCmd.Parameters.AddWithValue("userId", userId);
                insertCmd.Parameters.AddWithValue("previewRole", (object?)previewRole ?? DBNull.Value);
                insertCmd.Parameters.AddWithValue("revision", (object?)revision ?? DBNull.Value);
                insertCmd.Parameters.AddWithValue("role", entry.Role);
                insertCmd.Parameters.AddWithValue("madeFrom", (object?)entry.MadeFrom?.ToLowerInvariant() ?? DBNull.Value);
                await insertCmd.ExecuteNonQueryAsync();
            }

            await LogHistoryAsync(conn, tx, itemId, entry.Name, "added", userId);
        }
    }

    // Bought and customer parts are BOM rows (V-012); a made child without a vault item is kept
    // here as listed-only until a later package links it.
    private static async Task ReplaceBomRowsAsync(
        NpgsqlConnection conn, NpgsqlTransaction tx, Guid itemId, Handover handover, List<Unknown> unknown)
    {
        await using (var clearCmd = new NpgsqlCommand("DELETE FROM item_bom_rows WHERE item_id = @id;", conn, tx))
        {
            clearCmd.Parameters.AddWithValue("id", itemId);
            await clearCmd.ExecuteNonQueryAsync();
        }

        var rows = handover.Children.Where(c => c.Source != "made")
            .Select(c => (c.PartNumber, c.Quantity, c.Source, c.Description))
            .Concat(unknown.Select(u => (u.PartNumber, u.Quantity, Source: "made",
                Description: handover.Children.FirstOrDefault(c => c.Source == "made" && c.PartNumber == u.PartNumber)?.Description ?? "")))
            .ToList();

        var position = 0;
        foreach (var row in rows)
        {
            await using var cmd = new NpgsqlCommand(
                """
                INSERT INTO item_bom_rows (item_id, position, part_number, quantity, source, description)
                VALUES (@itemId, @position, @partNumber, @quantity, @source, @description);
                """, conn, tx);
            cmd.Parameters.AddWithValue("itemId", itemId);
            cmd.Parameters.AddWithValue("position", ++position);
            cmd.Parameters.AddWithValue("partNumber", row.PartNumber);
            cmd.Parameters.AddWithValue("quantity", row.Quantity);
            cmd.Parameters.AddWithValue("source", row.Source);
            cmd.Parameters.AddWithValue("description", row.Description);
            await cmd.ExecuteNonQueryAsync();
        }
    }

    private static async Task LogHistoryAsync(
        NpgsqlConnection conn, NpgsqlTransaction tx, Guid itemId, string fileName, string action, Guid userId)
    {
        await using var cmd = new NpgsqlCommand(
            "INSERT INTO item_attachment_history (item_id, file_name, action, user_id) VALUES (@itemId, @fileName, @action, @userId);",
            conn, tx);
        cmd.Parameters.AddWithValue("itemId", itemId);
        cmd.Parameters.AddWithValue("fileName", fileName);
        cmd.Parameters.AddWithValue("action", action);
        cmd.Parameters.AddWithValue("userId", userId);
        await cmd.ExecuteNonQueryAsync();
    }
}
