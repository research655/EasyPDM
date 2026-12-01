using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Npgsql;

namespace EasyPDM.Api.Tests;

// V2 (docs/SPEC.md; docs/DECISIONS.md V-003, V-006, V-012, V-013): the drawing tool's package --
// hand-over JSON v2 (sr-drawing-pack docs/engine/handover-schema.md) plus its files by role -- is
// accepted for one made item. Made children become "contains" links, bought and customer parts
// stay BOM rows, and a made child the vault has no item for is listed, never invented.
[Collection("EasyPDM database")]
public class PackageUploadTests
{
    private sealed record PackFile(string Role, string Name, byte[] Bytes, bool IsStep = false);

    private static string Sha(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    private static byte[] Text(string text) => Encoding.UTF8.GetBytes(text);

    private static async Task<HttpClient> AdminAsync(EasyPDMWebApplicationFactory factory)
    {
        var client = factory.CreateClient();
        await client.LoginAsync("admin", "admin");
        return client;
    }

    private static async Task<string> ReserveAsync(HttpClient client, string kind)
    {
        var response = await client.PostAsJsonAsync("/api/part-numbers/reserve", new { kind, count = 1 });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        return body.GetProperty("partNumbers")[0].GetString()!;
    }

    private static List<PackFile> StandardFiles(string partNumber, string tag = "a") =>
    [
        new("step", $"{partNumber}.step", Text($"ISO-10303-21; AP214 {partNumber} {tag}"), IsStep: true),
        new("step_ap242", $"{partNumber}.ap242.step", Text($"ISO-10303-21; AP242 {partNumber} {tag}")),
        new("bom_json", $"{partNumber}.bom.json", Text("{\"items\":[]}")),
        new("drawing_pdf", $"{partNumber}.pdf", Text($"%PDF-1.7 {partNumber} {tag}")),
    ];

    // Builds the hand-over JSON the way the drawing tool writes it.
    private static JsonObject Handover(string partNumber, string kind, IReadOnlyList<PackFile> files,
        IEnumerable<object>? children = null, string description = "Frame")
    {
        var step = files.Single(f => f.IsStep);
        var stepSha = Sha(step.Bytes);
        var fileRows = new JsonArray();
        foreach (var f in files)
        {
            fileRows.Add(new JsonObject
            {
                ["role"] = f.Role,
                ["name"] = f.Name,
                ["sha256"] = Sha(f.Bytes),
                ["made_from"] = f.IsStep ? null : stepSha,
            });
        }
        var childRows = new JsonArray();
        foreach (var c in children ?? [])
            childRows.Add(JsonSerializer.SerializeToNode(c));
        return new JsonObject
        {
            ["schema"] = "sparkcad-handover",
            ["schema_version"] = 2,
            ["kind"] = kind,
            ["part_number"] = partNumber,
            ["description"] = description,
            ["rev"] = "",
            ["status"] = "ready",
            ["draft_reasons"] = new JsonArray(),
            ["render_mode"] = "Exact Lines",
            ["step_sha256"] = stepSha,
            ["step_protocol"] = "AP214",
            ["files"] = fileRows,
            ["children"] = childRows,
            ["drawing_source"] = null,
        };
    }

    private static object Child(string partNumber, int qty, string source, string? kind, string description = "x") =>
        new { part_number = partNumber, qty, source, kind, description };

    private static MultipartFormDataContent Form(JsonObject handover, IEnumerable<PackFile> files, Guid? projectId = null)
    {
        var form = new MultipartFormDataContent();
        var partNumber = handover["part_number"]!.GetValue<string>();
        form.Add(new ByteArrayContent(Text(handover.ToJsonString())), "handover", $"{partNumber}.sparkcad.json");
        foreach (var f in files)
            form.Add(new ByteArrayContent(f.Bytes), "files", f.Name);
        if (projectId is not null)
            form.Add(new StringContent(projectId.Value.ToString()), "projectId");
        return form;
    }

    private static Task<HttpResponseMessage> UploadAsync(HttpClient client, JsonObject handover, IEnumerable<PackFile> files,
        Guid? projectId = null) =>
        client.PostAsync("/api/packages", Form(handover, files, projectId));

    private static async Task<JsonElement> OkAsync(HttpResponseMessage response)
    {
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static async Task<JsonElement> PackageOfAsync(HttpClient client, Guid itemId) =>
        await client.GetFromJsonAsync<JsonElement>($"/api/items/{itemId}/package");

    private static async Task<long> ScalarAsync(string sql, params (string Name, object Value)[] args)
    {
        await using var conn = new NpgsqlConnection(EasyPDMWebApplicationFactory.ConnectionString);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand(sql, conn);
        foreach (var (name, value) in args)
            cmd.Parameters.AddWithValue(name, value);
        return Convert.ToInt64(await cmd.ExecuteScalarAsync());
    }

    private static async Task AssertRefusedAsync(HttpResponseMessage response, string partNumber,
        HttpStatusCode status = HttpStatusCode.BadRequest, string? contains = null)
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.Equal(status, response.StatusCode);
        if (contains is not null)
            Assert.Contains(contains, text, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0, await ScalarAsync("SELECT count(*) FROM items WHERE part_number = @p;", ("p", partNumber)));
    }

    [Fact]
    public async Task Accepts_a_package_and_stores_each_file_by_role()
    {
        await using var factory = new EasyPDMWebApplicationFactory();
        using var client = await AdminAsync(factory);
        var number = await ReserveAsync(client, "ASY");
        var files = StandardFiles(number);
        files.Add(new("glb", $"{number}.glb", Text("glTF")));
        files.Add(new("drawing_source", $"{number}.srdrawing", Text("{\"sheets\":[]}")));

        var body = await OkAsync(await UploadAsync(client, Handover(number, "ASY", files), files));

        Assert.Equal(number, body.GetProperty("partNumber").GetString());
        Assert.True(body.GetProperty("created").GetBoolean());
        var itemId = body.GetProperty("itemId").GetGuid();

        var pack = await PackageOfAsync(client, itemId);
        Assert.Equal(number, pack.GetProperty("partNumber").GetString());
        Assert.Equal(Sha(files.Single(f => f.IsStep).Bytes), pack.GetProperty("stepSha256").GetString());
        var stored = pack.GetProperty("files").EnumerateArray().ToList();
        Assert.Equal(
            new[] { "bom_json", "drawing_pdf", "drawing_source", "glb", "handover", "step", "step_ap242" },
            stored.Select(f => f.GetProperty("role").GetString()!).Order().ToArray());

        var ap242 = stored.Single(f => f.GetProperty("role").GetString() == "step_ap242");
        Assert.Equal(Sha(files.Single(f => f.Role == "step_ap242").Bytes), ap242.GetProperty("sha256").GetString());
        Assert.Equal(Sha(files.Single(f => f.IsStep).Bytes), ap242.GetProperty("madeFrom").GetString());

        var download = await client.GetByteArrayAsync($"/api/attachments/{ap242.GetProperty("id").GetGuid()}/file");
        Assert.Equal(files.Single(f => f.Role == "step_ap242").Bytes, download);

        var item = await client.GetFromJsonAsync<JsonElement>($"/api/items/{itemId}");
        Assert.Equal("assembly", item.GetProperty("itemType").GetString());
    }

    [Fact]
    public async Task Stores_more_than_one_file_per_role()
    {
        await using var factory = new EasyPDMWebApplicationFactory();
        using var client = await AdminAsync(factory);
        var number = await ReserveAsync(client, "PRT");
        var files = StandardFiles(number);
        files.Add(new("drawing_dxf", $"{number}-Front.dxf", Text("0\nSECTION front")));
        files.Add(new("drawing_dxf", $"{number}-Top.dxf", Text("0\nSECTION top")));
        files.Add(new("gcode", $"{number}.gcode", Text("G0 X0")));

        var body = await OkAsync(await UploadAsync(client, Handover(number, "PRT", files), files));

        var pack = await PackageOfAsync(client, body.GetProperty("itemId").GetGuid());
        var dxf = pack.GetProperty("files").EnumerateArray().Where(f => f.GetProperty("role").GetString() == "drawing_dxf").ToList();
        Assert.Equal([$"{number}-Front.dxf", $"{number}-Top.dxf"], dxf.Select(f => f.GetProperty("name").GetString()!).Order().ToArray());
        Assert.Equal("part", (await client.GetFromJsonAsync<JsonElement>($"/api/items/{body.GetProperty("itemId").GetGuid()}")).GetProperty("itemType").GetString());
    }

    [Fact]
    public async Task Made_children_become_contains_links_and_bought_and_customer_parts_stay_bom_rows()
    {
        await using var factory = new EasyPDMWebApplicationFactory();
        using var client = await AdminAsync(factory);

        var bracket = await ReserveAsync(client, "PRT");
        var bracketFiles = StandardFiles(bracket);
        var bracketId = (await OkAsync(await UploadAsync(client, Handover(bracket, "PRT", bracketFiles), bracketFiles))).GetProperty("itemId").GetGuid();

        var frame = await ReserveAsync(client, "ASY");
        var frameFiles = StandardFiles(frame);
        var handover = Handover(frame, "ASY", frameFiles,
        [
            Child(bracket, 2, "made", "PRT", "Bracket"),
            Child("91292A111", 4, "bought", null, "Screw"),
            Child("CUST-77", 1, "customer", null, "Customer plate"),
        ]);

        var body = await OkAsync(await UploadAsync(client, handover, frameFiles));
        var frameId = body.GetProperty("itemId").GetGuid();

        var contains = body.GetProperty("contains").EnumerateArray().ToList();
        Assert.Single(contains);
        Assert.Equal(bracket, contains[0].GetProperty("partNumber").GetString());
        Assert.Equal(2, contains[0].GetProperty("quantity").GetInt32());
        Assert.Empty(body.GetProperty("unknownChildren").EnumerateArray());

        Assert.Equal(1, await ScalarAsync(
            "SELECT count(*) FROM item_relations WHERE parent_id = @p AND child_id = @c AND quantity = 2 AND from_package;",
            ("p", frameId), ("c", bracketId)));

        var pack = await PackageOfAsync(client, frameId);
        var rows = pack.GetProperty("bomRows").EnumerateArray().ToList();
        Assert.Equal(["91292A111", "CUST-77"], rows.Select(r => r.GetProperty("partNumber").GetString()!).ToArray());
        Assert.Equal(["bought", "customer"], rows.Select(r => r.GetProperty("source").GetString()!).ToArray());
        Assert.Equal(4, rows[0].GetProperty("quantity").GetInt32());

        Assert.Equal(0, await ScalarAsync("SELECT count(*) FROM items WHERE file_name IN ('Screw', 'Customer plate') OR part_number IN ('91292A111', 'CUST-77');"));
    }

    [Fact]
    public async Task Lists_a_made_child_the_vault_has_no_item_for_and_does_not_invent_it()
    {
        await using var factory = new EasyPDMWebApplicationFactory();
        using var client = await AdminAsync(factory);

        var reservedOnly = await ReserveAsync(client, "PRT");
        var neverIssued = "PRT-9998";
        var frame = await ReserveAsync(client, "ASY");
        var files = StandardFiles(frame);
        var itemsBefore = await ScalarAsync("SELECT count(*) FROM items;");
        var numbersBefore = await ScalarAsync("SELECT count(*) FROM part_numbers;");

        var body = await OkAsync(await UploadAsync(client, Handover(frame, "ASY", files,
        [
            Child(reservedOnly, 3, "made", "PRT"),
            Child(neverIssued, 1, "made", "PRT"),
        ]), files));

        Assert.Empty(body.GetProperty("contains").EnumerateArray());
        var unknown = body.GetProperty("unknownChildren").EnumerateArray().ToList();
        Assert.Equal(new[] { neverIssued, reservedOnly }.Order().ToArray(), unknown.Select(u => u.GetProperty("partNumber").GetString()!).Order().ToArray());
        Assert.Equal(3, unknown.Single(u => u.GetProperty("partNumber").GetString() == reservedOnly).GetProperty("quantity").GetInt32());

        Assert.Equal(itemsBefore + 1, await ScalarAsync("SELECT count(*) FROM items;"));
        Assert.Equal(numbersBefore, await ScalarAsync("SELECT count(*) FROM part_numbers;"));
        Assert.Equal(0, await ScalarAsync("SELECT count(*) FROM items WHERE part_number IN (@a, @b);", ("a", reservedOnly), ("b", neverIssued)));

        var pack = await PackageOfAsync(client, body.GetProperty("itemId").GetGuid());
        Assert.Equal(2, pack.GetProperty("unknownChildren").GetArrayLength());
    }

    [Fact]
    public async Task A_later_package_links_a_child_that_was_unknown_before()
    {
        await using var factory = new EasyPDMWebApplicationFactory();
        using var client = await AdminAsync(factory);

        var bracket = await ReserveAsync(client, "PRT");
        var frame = await ReserveAsync(client, "ASY");
        var frameFiles = StandardFiles(frame);
        var handover = Handover(frame, "ASY", frameFiles, [Child(bracket, 1, "made", "PRT")]);
        var first = await OkAsync(await UploadAsync(client, handover, frameFiles));
        Assert.Equal(1, first.GetProperty("unknownChildren").GetArrayLength());

        var bracketFiles = StandardFiles(bracket);
        await OkAsync(await UploadAsync(client, Handover(bracket, "PRT", bracketFiles), bracketFiles));

        var second = await OkAsync(await UploadAsync(client, handover, frameFiles));
        Assert.False(second.GetProperty("created").GetBoolean());
        Assert.Equal(1, second.GetProperty("contains").GetArrayLength());
        Assert.Empty(second.GetProperty("unknownChildren").EnumerateArray());
        var pack = await PackageOfAsync(client, second.GetProperty("itemId").GetGuid());
        Assert.Empty(pack.GetProperty("unknownChildren").EnumerateArray());
    }

    [Fact]
    public async Task A_new_package_replaces_the_old_files_and_package_links_but_keeps_links_made_by_hand()
    {
        await using var factory = new EasyPDMWebApplicationFactory();
        using var client = await AdminAsync(factory);

        var oldChild = await ReserveAsync(client, "PRT");
        var newChild = await ReserveAsync(client, "PRT");
        foreach (var n in new[] { oldChild, newChild })
        {
            var f = StandardFiles(n);
            await OkAsync(await UploadAsync(client, Handover(n, "PRT", f), f));
        }
        var projectId = await client.CreateProjectAsync($"Pkg {Guid.NewGuid()}");

        var frame = await ReserveAsync(client, "ASY");
        var v1 = StandardFiles(frame, "v1");
        var first = await OkAsync(await UploadAsync(client, Handover(frame, "ASY", v1, [Child(oldChild, 1, "made", "PRT")]), v1, projectId));
        var frameId = first.GetProperty("itemId").GetGuid();

        var manual = await client.CreateNodeAsync(projectId, "By hand", "part");
        (await client.PostAsJsonAsync($"/api/items/{frameId}/children", new { childId = manual })).EnsureSuccessStatusCode();

        var v2 = StandardFiles(frame, "v2");
        var second = await OkAsync(await UploadAsync(client, Handover(frame, "ASY", v2, [Child(newChild, 5, "made", "PRT")]), v2, projectId));

        Assert.Equal(frameId, second.GetProperty("itemId").GetGuid());
        var pack = await PackageOfAsync(client, frameId);
        Assert.Equal(Sha(v2.Single(f => f.IsStep).Bytes), pack.GetProperty("stepSha256").GetString());
        Assert.Equal(5, pack.GetProperty("files").GetArrayLength());
        Assert.Equal(1, pack.GetProperty("files").EnumerateArray().Count(f => f.GetProperty("role").GetString() == "step"));

        var children = (await ScalarAsync("SELECT count(*) FROM item_relations WHERE parent_id = @p;", ("p", frameId)));
        Assert.Equal(2, children);
        Assert.Equal(0, await ScalarAsync(
            "SELECT count(*) FROM item_relations r JOIN items c ON c.id = r.child_id WHERE r.parent_id = @p AND c.part_number = @n;",
            ("p", frameId), ("n", oldChild)));
        Assert.Equal(5, await ScalarAsync(
            "SELECT quantity FROM item_relations r JOIN items c ON c.id = r.child_id WHERE r.parent_id = @p AND c.part_number = @n;",
            ("p", frameId), ("n", newChild)));
        Assert.Equal(1, await ScalarAsync("SELECT count(*) FROM item_relations WHERE parent_id = @p AND child_id = @c AND NOT from_package;",
            ("p", frameId), ("c", manual)));
    }

    [Fact]
    public async Task Refuses_a_draft_a_missing_number_and_a_wrong_schema()
    {
        await using var factory = new EasyPDMWebApplicationFactory();
        using var client = await AdminAsync(factory);
        var number = await ReserveAsync(client, "PRT");
        var files = StandardFiles(number);

        var draft = Handover(number, "PRT", files);
        draft["status"] = "draft";
        draft["draft_reasons"] = new JsonArray("item has no vault part number");
        await AssertRefusedAsync(await UploadAsync(client, draft, files), number, contains: "draft");

        var noNumber = Handover(number, "PRT", files);
        noNumber["part_number"] = "";
        var response = await client.PostAsync("/api/packages", Form(noNumber, files));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);

        var v1 = Handover(number, "PRT", files);
        v1["schema_version"] = 1;
        await AssertRefusedAsync(await UploadAsync(client, v1, files), number, contains: "schema");

        var other = Handover(number, "PRT", files);
        other["schema"] = "something-else";
        await AssertRefusedAsync(await UploadAsync(client, other, files), number, contains: "schema");

        var noKind = Handover(number, "PRT", files);
        noKind["kind"] = null;
        await AssertRefusedAsync(await UploadAsync(client, noKind, files), number);
    }

    [Fact]
    public async Task Refuses_a_number_the_vault_did_not_issue_and_a_kind_that_does_not_fit()
    {
        await using var factory = new EasyPDMWebApplicationFactory();
        using var client = await AdminAsync(factory);

        var stray = "PRT-9997";
        var strayFiles = StandardFiles(stray);
        await AssertRefusedAsync(await UploadAsync(client, Handover(stray, "PRT", strayFiles), strayFiles), stray, contains: "not issued");

        var number = await ReserveAsync(client, "PRT");
        var files = StandardFiles(number);
        var wrongKind = Handover(number, "ASY", files);
        await AssertRefusedAsync(await UploadAsync(client, wrongKind, files), number, contains: "kind");

        var malformed = "prt-1";
        var malformedFiles = StandardFiles("prt-1");
        var response = await UploadAsync(client, Handover(malformed, "PRT", malformedFiles), malformedFiles);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Refuses_files_that_do_not_match_the_record_and_stores_nothing()
    {
        await using var factory = new EasyPDMWebApplicationFactory();
        using var client = await AdminAsync(factory);
        var number = await ReserveAsync(client, "PRT");
        var files = StandardFiles(number);
        var handover = Handover(number, "PRT", files);

        var changed = files.Select(f => f.Role == "drawing_pdf" ? f with { Bytes = Text("tampered") } : f).ToList();
        await AssertRefusedAsync(await UploadAsync(client, handover, changed), number, contains: "sha256");

        var missing = files.Where(f => f.Role != "drawing_pdf").ToList();
        await AssertRefusedAsync(await UploadAsync(client, handover, missing), number, contains: "missing");

        var extra = files.Append(new("nc", $"{number}.nc", Text("N1"))).ToList();
        await AssertRefusedAsync(await UploadAsync(client, handover, extra), number, contains: "not listed");

        Assert.Equal(0, await ScalarAsync(
            "SELECT count(*) FROM item_attachments a JOIN items i ON i.id = a.item_id WHERE i.part_number = @p;", ("p", number)));
        Assert.Equal(1, await ScalarAsync("SELECT count(*) FROM part_numbers WHERE part_number = @p AND used_at IS NULL;", ("p", number)));
    }

    [Fact]
    public async Task Refuses_a_step_that_does_not_match_the_fingerprint_and_a_file_made_from_another_step()
    {
        await using var factory = new EasyPDMWebApplicationFactory();
        using var client = await AdminAsync(factory);
        var number = await ReserveAsync(client, "PRT");
        var files = StandardFiles(number);

        var wrongFingerprint = Handover(number, "PRT", files);
        wrongFingerprint["step_sha256"] = new string('a', 64);
        await AssertRefusedAsync(await UploadAsync(client, wrongFingerprint, files), number, contains: "step_sha256");

        var staleFile = Handover(number, "PRT", files);
        staleFile["files"]!.AsArray().Single(f => f!["role"]!.GetValue<string>() == "drawing_pdf")!["made_from"] = new string('b', 64);
        await AssertRefusedAsync(await UploadAsync(client, staleFile, files), number, contains: "made_from");

        var noStep = files.Where(f => !f.IsStep).ToList();
        var handoverNoStep = Handover(number, "PRT", files);
        handoverNoStep["files"] = new JsonArray(handoverNoStep["files"]!.AsArray()
            .Where(f => f!["role"]!.GetValue<string>() != "step").Select(f => f!.DeepClone()).ToArray());
        await AssertRefusedAsync(await UploadAsync(client, handoverNoStep, noStep), number, contains: "step");
    }

    [Fact]
    public async Task Refuses_unknown_roles_duplicate_names_and_unsafe_names()
    {
        await using var factory = new EasyPDMWebApplicationFactory();
        using var client = await AdminAsync(factory);
        var number = await ReserveAsync(client, "PRT");

        var unknownRole = StandardFiles(number);
        unknownRole.Add(new("mystery", $"{number}.bin", Text("x")));
        await AssertRefusedAsync(await UploadAsync(client, Handover(number, "PRT", unknownRole), unknownRole), number, contains: "role");

        var dup = StandardFiles(number);
        dup.Add(new("drawing_dxf", $"{number}.pdf", Text("same name")));
        var dupResponse = await UploadAsync(client, Handover(number, "PRT", dup), dup);
        Assert.Equal(HttpStatusCode.BadRequest, dupResponse.StatusCode);
        Assert.Equal(0, await ScalarAsync("SELECT count(*) FROM items WHERE part_number = @p;", ("p", number)));

        var unsafeName = StandardFiles(number);
        unsafeName.Add(new("drawing_dxf", "..\\evil.dxf", Text("x")));
        var unsafeResponse = await UploadAsync(client, Handover(number, "PRT", unsafeName), unsafeName);
        Assert.Equal(HttpStatusCode.BadRequest, unsafeResponse.StatusCode);
        Assert.Equal(0, await ScalarAsync("SELECT count(*) FROM items WHERE part_number = @p;", ("p", number)));
    }

    [Fact]
    public async Task Refuses_a_second_step_or_ap242_entry()
    {
        await using var factory = new EasyPDMWebApplicationFactory();
        using var client = await AdminAsync(factory);
        var number = await ReserveAsync(client, "PRT");
        var files = StandardFiles(number);
        files.Add(new("step_ap242", $"{number}.second.step", Text("another AP242")));

        await AssertRefusedAsync(await UploadAsync(client, Handover(number, "PRT", files), files), number, contains: "step_ap242");
    }

    [Fact]
    public async Task Refuses_a_made_child_that_would_contain_its_own_parent()
    {
        await using var factory = new EasyPDMWebApplicationFactory();
        using var client = await AdminAsync(factory);

        var sub = await ReserveAsync(client, "SUB");
        var top = await ReserveAsync(client, "ASY");
        var topFiles = StandardFiles(top);
        await OkAsync(await UploadAsync(client, Handover(top, "ASY", topFiles), topFiles));
        var subFiles = StandardFiles(sub);
        await OkAsync(await UploadAsync(client, Handover(sub, "SUB", subFiles, [Child(top, 1, "made", "ASY")]), subFiles));

        var again = StandardFiles(top, "again");
        var response = await UploadAsync(client, Handover(top, "ASY", again, [Child(sub, 1, "made", "SUB")]), again);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("itself", await response.Content.ReadAsStringAsync(), StringComparison.OrdinalIgnoreCase);

        var selfFiles = StandardFiles(top, "self");
        var selfResponse = await UploadAsync(client, Handover(top, "ASY", selfFiles, [Child(top, 1, "made", "ASY")]), selfFiles);
        Assert.Equal(HttpStatusCode.BadRequest, selfResponse.StatusCode);
    }

    [Fact]
    public async Task Refuses_a_package_for_an_item_that_is_no_longer_in_progress()
    {
        await using var factory = new EasyPDMWebApplicationFactory();
        using var client = await AdminAsync(factory);
        var number = await ReserveAsync(client, "PRT");
        var files = StandardFiles(number);
        var itemId = (await OkAsync(await UploadAsync(client, Handover(number, "PRT", files), files))).GetProperty("itemId").GetGuid();

        await using (var conn = new NpgsqlConnection(EasyPDMWebApplicationFactory.ConnectionString))
        {
            await conn.OpenAsync();
            await using var cmd = new NpgsqlCommand("UPDATE items SET status = 'wydany' WHERE id = @id;", conn);
            cmd.Parameters.AddWithValue("id", itemId);
            await cmd.ExecuteNonQueryAsync();
        }

        var next = StandardFiles(number, "next");
        var response = await UploadAsync(client, Handover(number, "PRT", next), next);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("In progress", await response.Content.ReadAsStringAsync());
        var pack = await PackageOfAsync(client, itemId);
        Assert.Equal(Sha(files.Single(f => f.IsStep).Bytes), pack.GetProperty("stepSha256").GetString());
    }

    [Fact]
    public async Task Refuses_a_package_for_a_project_the_user_cannot_use_and_needs_a_login()
    {
        await using var factory = new EasyPDMWebApplicationFactory();
        using var admin = await AdminAsync(factory);
        var number = await ReserveAsync(admin, "PRT");
        var files = StandardFiles(number);
        var projectId = await admin.CreateProjectAsync($"Closed {Guid.NewGuid()}");

        var anonymous = factory.CreateClient();
        var noLogin = await UploadAsync(anonymous, Handover(number, "PRT", files), files);
        Assert.Equal(HttpStatusCode.Unauthorized, noLogin.StatusCode);

        var username = "pk" + Guid.NewGuid().ToString("N")[..8];
        await admin.CreateUserAsync(username, "Passw0rd!x1");
        using var plain = factory.CreateClient();
        await plain.LoginAsync(username, "Passw0rd!x1");
        var forbidden = await UploadAsync(plain, Handover(number, "PRT", files), files, projectId);
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
        Assert.Equal(0, await ScalarAsync("SELECT count(*) FROM items WHERE part_number = @p;", ("p", number)));
    }

    [Fact]
    public async Task Puts_the_item_in_the_project_when_one_is_given()
    {
        await using var factory = new EasyPDMWebApplicationFactory();
        using var client = await AdminAsync(factory);
        var projectId = await client.CreateProjectAsync($"Pkg project {Guid.NewGuid()}");
        var number = await ReserveAsync(client, "SUB");
        var files = StandardFiles(number);

        var body = await OkAsync(await UploadAsync(client, Handover(number, "SUB", files, description: "Gearbox"), files, projectId));

        Assert.Equal(1, await ScalarAsync(
            "SELECT count(*) FROM items WHERE id = @id AND project_id = @p AND file_name = 'Gearbox' AND item_type = 'assembly';",
            ("id", body.GetProperty("itemId").GetGuid()), ("p", projectId)));
    }
}
