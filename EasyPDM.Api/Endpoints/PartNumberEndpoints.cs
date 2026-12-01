using System.Text.RegularExpressions;
using Npgsql;

// sparkCAD part numbers (docs/SPEC.md V1; docs/DECISIONS.md V-004, V-005, V-012). The Fusion add-in
// reserves numbers here before the drawing exists; an item later takes one of them. The rules that
// must hold for every caller (issued only once, taken only once) are enforced by the database in
// db/migrations/087_part_numbers.sql; this file only hands numbers out and reads them back.
static class PartNumbers
{
    public static readonly string[] Kinds = ["PRT", "SUB", "ASY", "CBL", "WIR"];
    public const int MaxNumber = 9999;
    public const int MaxReserveCount = 500;

    private static readonly Regex FormatRegex = new(@"^(PRT|SUB|ASY|CBL|WIR)-\d{4}$", RegexOptions.CultureInvariant);

    public static bool IsWellFormed(string? partNumber) =>
        partNumber is not null && FormatRegex.IsMatch(partNumber) && partNumber[4..] != "0000";

    public static string Format(string kind, int number) => $"{kind}-{number:D4}";

    // Which kinds an item type takes (V-019, D10a). The database holds every writer to the same
    // rule (items_part_number_kind, migration 088); this list gives the API its clear answer and
    // tells the web app what to offer.
    public static string[] KindsFor(string itemType) => itemType switch
    {
        "part" => ["PRT", "CBL", "WIR"],
        "assembly" => ["SUB", "ASY"],
        _ => [],
    };

    // The refusal text for a number or kind on the wrong item type, or null when it fits.
    public static string? KindMismatch(string itemType, string kind, string? partNumber = null)
    {
        var allowed = KindsFor(itemType);
        if (allowed.Contains(kind))
            return null;
        var what = partNumber is null ? $"Kind {kind}" : $"Part number {partNumber}";
        var list = string.Join(", ", allowed[..^1]) + " or " + allowed[^1];
        return $"{what} does not fit a {itemType}: a {itemType} takes {list}.";
    }

    // Hands out the next `count` numbers of one kind to `user`, inside the caller's transaction,
    // so a caller that fails later gives them back with its rollback. The row lock taken by the
    // counter UPDATE serialises concurrent reservations of one kind; the condition refuses a
    // batch that would run past four digits instead of cutting it (null: not enough left).
    public static async Task<(List<string> Numbers, DateTime ReservedAt)?> ReserveAsync(
        NpgsqlConnection conn, NpgsqlTransaction tx, string kind, int count, CurrentUser user)
    {
        int last;
        await using (var bump = new NpgsqlCommand(
            """
            UPDATE part_number_counters SET last_number = last_number + @count
            WHERE kind = @kind AND last_number + @count <= @max
            RETURNING last_number;
            """, conn, tx))
        {
            bump.Parameters.AddWithValue("kind", kind);
            bump.Parameters.AddWithValue("count", count);
            bump.Parameters.AddWithValue("max", MaxNumber);
            if (await bump.ExecuteScalarAsync() is not int value)
                return null;
            last = value;
        }

        var first = last - count + 1;
        DateTime reservedAt;
        await using (var insert = new NpgsqlCommand(
            """
            INSERT INTO part_numbers (part_number, kind, number, reserved_by, reserved_by_name)
            SELECT @kind || '-' || lpad(n::text, 4, '0'), @kind, n, @userId, @userName
            FROM generate_series(@first, @last) AS n
            RETURNING reserved_at;
            """, conn, tx))
        {
            insert.Parameters.AddWithValue("kind", kind);
            insert.Parameters.AddWithValue("first", first);
            insert.Parameters.AddWithValue("last", last);
            insert.Parameters.AddWithValue("userId", user.Id);
            insert.Parameters.AddWithValue("userName", user.DisplayName);
            reservedAt = (DateTime)(await insert.ExecuteScalarAsync())!;
        }

        return (Enumerable.Range(first, count).Select(n => Format(kind, n)).ToList(), reservedAt);
    }

    public static IResult NoneLeft(string kind) =>
        Results.Conflict($"Not enough {kind} numbers left (the last is {Format(kind, MaxNumber)}).");

    // Maps the database's refusal of a part number on an item to an HTTP answer, or null when the
    // exception is about something else. Constraint names come from migration 087.
    public static IResult? RefusalFor(PostgresException ex, string partNumber) => ex.ConstraintName switch
    {
        "items_part_number_used" or "items_part_number_unique" =>
            Results.Conflict($"Part number {partNumber} is already used."),
        "items_part_number_issued" =>
            Results.BadRequest($"Part number {partNumber} was not issued by the vault."),
        "items_part_number_kind" =>
            Results.BadRequest($"Part number {partNumber} does not fit this item type: PRT, CBL and WIR go on parts, SUB and ASY on assemblies."),
        _ => null,
    };
}

static class PartNumberEndpoints
{
    public static void MapPartNumberEndpoints(this WebApplication app, string connectionString)
    {
        // POST /api/part-numbers/reserve   body: { "kind": "PRT", "count": 3 }
        // Hands out the next `count` numbers of one kind to the logged-in user, all or nothing.
        app.MapPost("/api/part-numbers/reserve", async (ReservePartNumbersRequest body, HttpContext ctx) =>
        {
            if (body.Kind is null || !PartNumbers.Kinds.Contains(body.Kind))
                return Results.BadRequest($"Unknown kind. Allowed: {string.Join(", ", PartNumbers.Kinds)}.");
            if (body.Count is < 1 or > PartNumbers.MaxReserveCount)
                return Results.BadRequest($"Count must be between 1 and {PartNumbers.MaxReserveCount}.");

            var user = (CurrentUser)ctx.Items["CurrentUser"]!;

            await using var conn = new NpgsqlConnection(connectionString);
            await conn.OpenAsync();
            await using var tx = await conn.BeginTransactionAsync();

            if (await PartNumbers.ReserveAsync(conn, tx, body.Kind, body.Count, user) is not { } reserved)
                return PartNumbers.NoneLeft(body.Kind);
            var (numbers, reservedAt) = reserved;

            await tx.CommitAsync();

            return Results.Created($"/api/part-numbers/{numbers[0]}", new
            {
                kind = body.Kind,
                partNumbers = numbers,
                reservedById = user.Id,
                reservedByName = user.DisplayName,
                reservedAt,
            });
        });

        // GET /api/part-numbers/{partNumber} — who reserved a number, when, and the item using it.
        app.MapGet("/api/part-numbers/{partNumber}", async (string partNumber) =>
        {
            await using var conn = new NpgsqlConnection(connectionString);
            await conn.OpenAsync();
            await using var cmd = new NpgsqlCommand(
                """
                SELECT p.part_number, p.kind, p.number, p.reserved_by, p.reserved_by_name, p.reserved_at,
                       p.used_at, i.id
                FROM part_numbers p
                LEFT JOIN items i ON i.part_number = p.part_number
                WHERE p.part_number = @partNumber;
                """, conn);
            cmd.Parameters.AddWithValue("partNumber", partNumber);
            await using var reader = await cmd.ExecuteReaderAsync();
            if (!await reader.ReadAsync())
                return Results.NotFound();

            return Results.Ok(new
            {
                partNumber = reader.GetString(0),
                kind = reader.GetString(1),
                number = reader.GetInt32(2),
                reservedById = reader.IsDBNull(3) ? (Guid?)null : reader.GetGuid(3),
                reservedByName = reader.GetString(4),
                reservedAt = reader.GetDateTime(5),
                usedAt = reader.IsDBNull(6) ? (DateTime?)null : reader.GetDateTime(6),
                itemId = reader.IsDBNull(7) ? (Guid?)null : reader.GetGuid(7),
            });
        });
    }
}

record ReservePartNumbersRequest(string? Kind, int Count);

// Thrown inside a transaction that needed one more number of a kind with none left; the endpoint
// answers it with PartNumbers.NoneLeft and the transaction rolls back.
sealed class PartNumbersExhaustedException(string kind) : Exception($"No {kind} numbers left.")
{
    public string Kind { get; } = kind;
}
