using System.Text.RegularExpressions;
using Npgsql;

// sparkCAD part numbers (docs/SPEC.md V1; docs/DECISIONS.md V-004, V-005, V-012). The Fusion add-in
// reserves numbers here before the drawing exists; an item later takes one of them. The rules that
// must hold for every caller (issued only once, taken only once) are enforced by the database in
// db/migrations/060_part_numbers.sql; this file only hands numbers out and reads them back.
static class PartNumbers
{
    public static readonly string[] Kinds = ["PRT", "SUB", "ASY", "CBL", "WIR"];
    public const int MaxNumber = 9999;
    public const int MaxReserveCount = 500;

    private static readonly Regex FormatRegex = new(@"^(PRT|SUB|ASY|CBL|WIR)-\d{4}$", RegexOptions.CultureInvariant);

    public static bool IsWellFormed(string? partNumber) =>
        partNumber is not null && FormatRegex.IsMatch(partNumber) && partNumber[4..] != "0000";

    public static string Format(string kind, int number) => $"{kind}-{number:D4}";

    // Maps the database's refusal of a part number on an item to an HTTP answer, or null when the
    // exception is about something else. Constraint names come from migration 060.
    public static IResult? RefusalFor(PostgresException ex, string partNumber) => ex.ConstraintName switch
    {
        "items_part_number_used" or "items_part_number_unique" =>
            Results.Conflict($"Part number {partNumber} is already used."),
        "items_part_number_issued" =>
            Results.BadRequest($"Part number {partNumber} was not issued by the vault."),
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

            // The row lock taken by this UPDATE serialises concurrent reservations of one kind, and
            // the condition refuses a batch that would run past four digits instead of cutting it.
            int last;
            await using (var bump = new NpgsqlCommand(
                """
                UPDATE part_number_counters SET last_number = last_number + @count
                WHERE kind = @kind AND last_number + @count <= @max
                RETURNING last_number;
                """, conn, tx))
            {
                bump.Parameters.AddWithValue("kind", body.Kind);
                bump.Parameters.AddWithValue("count", body.Count);
                bump.Parameters.AddWithValue("max", PartNumbers.MaxNumber);
                if (await bump.ExecuteScalarAsync() is not int value)
                    return Results.Conflict($"Not enough {body.Kind} numbers left (the last is {PartNumbers.Format(body.Kind, PartNumbers.MaxNumber)}).");
                last = value;
            }

            var first = last - body.Count + 1;
            DateTime reservedAt;
            await using (var insert = new NpgsqlCommand(
                """
                INSERT INTO part_numbers (part_number, kind, number, reserved_by, reserved_by_name)
                SELECT @kind || '-' || lpad(n::text, 4, '0'), @kind, n, @userId, @userName
                FROM generate_series(@first, @last) AS n
                RETURNING reserved_at;
                """, conn, tx))
            {
                insert.Parameters.AddWithValue("kind", body.Kind);
                insert.Parameters.AddWithValue("first", first);
                insert.Parameters.AddWithValue("last", last);
                insert.Parameters.AddWithValue("userId", user.Id);
                insert.Parameters.AddWithValue("userName", user.DisplayName);
                reservedAt = (DateTime)(await insert.ExecuteScalarAsync())!;
            }

            await tx.CommitAsync();

            var numbers = Enumerable.Range(first, body.Count).Select(n => PartNumbers.Format(body.Kind, n)).ToList();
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
