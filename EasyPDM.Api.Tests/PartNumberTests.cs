using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Npgsql;

namespace EasyPDM.Api.Tests;

// sparkCAD V1 (docs/SPEC.md, V-004, V-005 as amended by V-012): the vault hands out part numbers
// PRT/SUB/ASY/CBL/WIR-#### from one counter per kind, records who reserved each one and when,
// never issues a number twice, and refuses an item whose number it did not issue or that is
// already used. The whole test database is shared by every class in the collection, so these
// tests compare against the counter they find rather than assuming it starts at 1.
[Collection("EasyPDM database")]
public class PartNumberTests
{
    private const string AdminUsername = "admin";
    private const string AdminPassword = "admin";
    private static readonly Regex Format = new(@"^(PRT|SUB|ASY|CBL|WIR)-\d{4}$");

    private static async Task<HttpClient> AdminAsync(EasyPDMWebApplicationFactory factory)
    {
        var client = factory.CreateClient();
        await client.LoginAsync(AdminUsername, AdminPassword);
        return client;
    }

    private static Task<HttpResponseMessage> ReserveRawAsync(HttpClient client, string kind, int count) =>
        client.PostAsJsonAsync("/api/part-numbers/reserve", new { kind, count });

    private static async Task<List<string>> ReserveAsync(HttpClient client, string kind, int count)
    {
        var response = await ReserveRawAsync(client, kind, count);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(kind, body.GetProperty("kind").GetString());
        return body.GetProperty("partNumbers").EnumerateArray().Select(e => e.GetString()!).ToList();
    }

    private static int NumberOf(string partNumber) => int.Parse(partNumber[4..]);

    private static Task<HttpResponseMessage> CreateRawAsync(HttpClient client, Guid projectId, string name, string itemType, string? partNumber) =>
        client.PostAsJsonAsync($"/api/projects/{projectId}/nodes", new
        {
            name,
            itemType,
            properties = (object?)null,
            parentId = (Guid?)null,
            partNumber,
        });

    private static async Task<JsonElement> LookupAsync(HttpClient client, string partNumber)
    {
        var response = await client.GetAsync($"/api/part-numbers/{partNumber}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static async Task<long> CountItemsNamedAsync(string name)
    {
        await using var conn = new NpgsqlConnection(EasyPDMWebApplicationFactory.ConnectionString);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand("SELECT count(*) FROM items WHERE file_name = @name;", conn);
        cmd.Parameters.AddWithValue("name", name);
        return (long)(await cmd.ExecuteScalarAsync())!;
    }

    [Fact]
    public async Task Reserve_hands_out_the_next_numbers_of_each_kind_with_four_digits()
    {
        await using var factory = new EasyPDMWebApplicationFactory();
        using var client = await AdminAsync(factory);

        foreach (var kind in new[] { "PRT", "SUB", "ASY", "CBL" })
        {
            var first = await ReserveAsync(client, kind, 1);
            var next = await ReserveAsync(client, kind, 3);

            Assert.Single(first);
            Assert.Equal(3, next.Count);
            Assert.All(first.Concat(next), pn => Assert.Matches(Format, pn));
            Assert.All(first.Concat(next), pn => Assert.StartsWith(kind + "-", pn));
            // The next call continues the same counter: no gap, no repeat.
            var start = NumberOf(first[0]);
            Assert.Equal(new[] { start + 1, start + 2, start + 3 }, next.Select(NumberOf));
        }

        // One counter per kind: reserving many PRT numbers does not move the SUB counter.
        var subBefore = NumberOf((await ReserveAsync(client, "SUB", 1))[0]);
        await ReserveAsync(client, "PRT", 7);
        var subAfter = NumberOf((await ReserveAsync(client, "SUB", 1))[0]);
        Assert.Equal(subBefore + 1, subAfter);
    }

    [Fact]
    public async Task Reserve_refuses_unknown_kinds_and_bad_counts_without_using_a_number()
    {
        await using var factory = new EasyPDMWebApplicationFactory();
        using var client = await AdminAsync(factory);

        var before = NumberOf((await ReserveAsync(client, "ASY", 1))[0]);

        // MFR and CUS were dropped by V-012: bought and customer parts get no vault item.
        foreach (var kind in new[] { "MFR", "CUS", "prt", "XYZ", "" })
            Assert.Equal(HttpStatusCode.BadRequest, (await ReserveRawAsync(client, kind, 1)).StatusCode);
        foreach (var count in new[] { 0, -1, 501 })
            Assert.Equal(HttpStatusCode.BadRequest, (await ReserveRawAsync(client, "ASY", count)).StatusCode);

        var after = NumberOf((await ReserveAsync(client, "ASY", 1))[0]);
        Assert.Equal(before + 1, after);
    }

    [Fact]
    public async Task Reserve_needs_a_login()
    {
        await using var factory = new EasyPDMWebApplicationFactory();
        using var anonymous = factory.CreateClient();

        var response = await ReserveRawAsync(anonymous, "PRT", 1);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Reserve_records_who_reserved_each_number_and_when()
    {
        await using var factory = new EasyPDMWebApplicationFactory();
        using var admin = await AdminAsync(factory);
        var username = $"fusion-{Guid.NewGuid():N}"[..20];
        var userId = await admin.CreateUserAsync(username, "haslo123");

        using var engineer = factory.CreateClient();
        await engineer.LoginAsync(username, "haslo123");

        var startedAt = DateTimeOffset.UtcNow.AddMinutes(-1);
        var numbers = await ReserveAsync(engineer, "CBL", 2);
        var endedAt = DateTimeOffset.UtcNow.AddMinutes(1);

        foreach (var pn in numbers)
        {
            var record = await LookupAsync(admin, pn);
            Assert.Equal(pn, record.GetProperty("partNumber").GetString());
            Assert.Equal("CBL", record.GetProperty("kind").GetString());
            Assert.Equal(NumberOf(pn), record.GetProperty("number").GetInt32());
            // The engineer reserved it, not the admin who is reading it back.
            Assert.Equal(userId, record.GetProperty("reservedById").GetGuid());
            Assert.Equal(username, record.GetProperty("reservedByName").GetString());
            var reservedAt = record.GetProperty("reservedAt").GetDateTimeOffset();
            Assert.InRange(reservedAt, startedAt, endedAt);
            Assert.Equal(JsonValueKind.Null, record.GetProperty("usedAt").ValueKind);
            Assert.Equal(JsonValueKind.Null, record.GetProperty("itemId").ValueKind);
        }

        // A number the vault never issued has no record.
        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync("/api/part-numbers/MFR-0001")).StatusCode);
    }

    [Fact]
    public async Task Concurrent_reservations_never_hand_out_the_same_number_twice()
    {
        await using var factory = new EasyPDMWebApplicationFactory();
        using var client = await AdminAsync(factory);

        var batches = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => ReserveAsync(client, "PRT", 5)));
        var all = batches.SelectMany(b => b).ToList();

        Assert.Equal(40, all.Count);
        Assert.Equal(40, all.Distinct().Count());
        // Together they are one unbroken run of the counter.
        var sorted = all.Select(NumberOf).OrderBy(n => n).ToList();
        Assert.Equal(Enumerable.Range(sorted[0], 40), sorted);
    }

    [Fact]
    public async Task Reserve_stops_at_9999_instead_of_growing_a_fifth_digit()
    {
        await using var factory = new EasyPDMWebApplicationFactory();
        using var client = await AdminAsync(factory);
        // Make sure the app (and its migrations) has started before touching the counter.
        await ReserveAsync(client, "WIR", 1);

        await using var conn = new NpgsqlConnection(EasyPDMWebApplicationFactory.ConnectionString);
        await conn.OpenAsync();
        int original;
        await using (var read = new NpgsqlCommand("SELECT last_number FROM part_number_counters WHERE kind = 'WIR';", conn))
            original = (int)(await read.ExecuteScalarAsync())!;
        try
        {
            await using (var set = new NpgsqlCommand("UPDATE part_number_counters SET last_number = 9997 WHERE kind = 'WIR';", conn))
                await set.ExecuteNonQueryAsync();

            // Asking for more than is left gives nothing at all, not a partial batch.
            Assert.Equal(HttpStatusCode.Conflict, (await ReserveRawAsync(client, "WIR", 3)).StatusCode);
            Assert.Equal(new[] { "WIR-9998", "WIR-9999" }, await ReserveAsync(client, "WIR", 2));
            Assert.Equal(HttpStatusCode.Conflict, (await ReserveRawAsync(client, "WIR", 1)).StatusCode);
        }
        finally
        {
            await using var restore = new NpgsqlCommand("UPDATE part_number_counters SET last_number = @n WHERE kind = 'WIR';", conn);
            restore.Parameters.AddWithValue("n", original);
            await restore.ExecuteNonQueryAsync();
        }
    }

    [Fact]
    public async Task Create_accepts_an_issued_number_and_marks_it_used()
    {
        await using var factory = new EasyPDMWebApplicationFactory();
        using var client = await AdminAsync(factory);
        var projectId = await client.CreateProjectAsync($"V1 {Guid.NewGuid()}");
        var pn = (await ReserveAsync(client, "ASY", 1))[0];

        var response = await CreateRawAsync(client, projectId, $"Frame {Guid.NewGuid()}", "assembly", pn);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var created = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(pn, created.GetProperty("partNumber").GetString());
        var itemId = created.GetProperty("id").GetGuid();

        var item = await (await client.GetAsync($"/api/items/{itemId}")).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(pn, item.GetProperty("partNumber").GetString());

        var record = await LookupAsync(client, pn);
        Assert.NotEqual(JsonValueKind.Null, record.GetProperty("usedAt").ValueKind);
        Assert.Equal(itemId, record.GetProperty("itemId").GetGuid());
    }

    [Fact]
    public async Task Create_refuses_a_number_the_vault_did_not_issue()
    {
        await using var factory = new EasyPDMWebApplicationFactory();
        using var client = await AdminAsync(factory);
        var projectId = await client.CreateProjectAsync($"V1 {Guid.NewGuid()}");

        // Well formed but past the counter, so never issued.
        var last = NumberOf((await ReserveAsync(client, "PRT", 1))[0]);
        var neverIssued = $"PRT-{last + 100:D4}";

        foreach (var pn in new[] { neverIssued, "MFR-0001", "CUS-0001", "PRT-12", "prt-0001", "PRT-00001", "anything" })
        {
            var name = $"Bracket {Guid.NewGuid()}";
            var response = await CreateRawAsync(client, projectId, name, "part", pn);

            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.Equal(0, await CountItemsNamedAsync(name));
        }

        // Refusing it did not issue it either.
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/part-numbers/{neverIssued}")).StatusCode);
    }

    [Fact]
    public async Task Create_refuses_a_number_already_used_even_after_its_item_was_deleted()
    {
        await using var factory = new EasyPDMWebApplicationFactory();
        using var client = await AdminAsync(factory);
        var projectId = await client.CreateProjectAsync($"V1 {Guid.NewGuid()}");
        var pn = (await ReserveAsync(client, "PRT", 1))[0];

        var first = await CreateRawAsync(client, projectId, $"Plate {Guid.NewGuid()}", "part", pn);
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        var firstId = (await first.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();

        var secondName = $"Plate copy {Guid.NewGuid()}";
        var second = await CreateRawAsync(client, projectId, secondName, "part", pn);
        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
        Assert.Equal(0, await CountItemsNamedAsync(secondName));
        Assert.Equal(firstId, (await LookupAsync(client, pn)).GetProperty("itemId").GetGuid());

        // Deleting the item does not give its number back: numbers are never reused.
        Assert.Equal(HttpStatusCode.OK, (await client.DeleteAsync($"/api/items/{firstId}")).StatusCode);
        var third = await CreateRawAsync(client, projectId, $"Plate again {Guid.NewGuid()}", "part", pn);
        Assert.Equal(HttpStatusCode.Conflict, third.StatusCode);
        Assert.NotEqual(JsonValueKind.Null, (await LookupAsync(client, pn)).GetProperty("usedAt").ValueKind);
    }

    [Fact]
    public async Task Two_items_racing_for_one_number_only_one_gets_it()
    {
        await using var factory = new EasyPDMWebApplicationFactory();
        using var client = await AdminAsync(factory);
        var projectId = await client.CreateProjectAsync($"V1 {Guid.NewGuid()}");
        var pn = (await ReserveAsync(client, "SUB", 1))[0];

        var responses = await Task.WhenAll(Enumerable.Range(0, 6).Select(i =>
            CreateRawAsync(client, projectId, $"Sub {i} {Guid.NewGuid()}", "assembly", pn)));

        Assert.Single(responses, r => r.StatusCode == HttpStatusCode.Created);
        Assert.All(responses.Where(r => r.StatusCode != HttpStatusCode.Created),
            r => Assert.Equal(HttpStatusCode.Conflict, r.StatusCode));
    }

    [Fact]
    public async Task Only_parts_and_assemblies_carry_a_part_number()
    {
        await using var factory = new EasyPDMWebApplicationFactory();
        using var client = await AdminAsync(factory);
        var projectId = await client.CreateProjectAsync($"V1 {Guid.NewGuid()}");
        var pn = (await ReserveAsync(client, "PRT", 1))[0];

        foreach (var itemType in new[] { "folder", "file" })
        {
            var name = $"{itemType} {Guid.NewGuid()}";
            Assert.Equal(HttpStatusCode.BadRequest, (await CreateRawAsync(client, projectId, name, itemType, pn)).StatusCode);
            Assert.Equal(0, await CountItemsNamedAsync(name));
        }

        // The refused attempts did not use the number up.
        Assert.Equal(JsonValueKind.Null, (await LookupAsync(client, pn)).GetProperty("usedAt").ValueKind);
        Assert.Equal(HttpStatusCode.Created, (await CreateRawAsync(client, projectId, $"Part {Guid.NewGuid()}", "part", pn)).StatusCode);
    }

    [Fact]
    public async Task Create_without_a_part_number_works_as_before()
    {
        await using var factory = new EasyPDMWebApplicationFactory();
        using var client = await AdminAsync(factory);
        var projectId = await client.CreateProjectAsync($"V1 {Guid.NewGuid()}");

        var response = await CreateRawAsync(client, projectId, $"Loose part {Guid.NewGuid()}", "part", null);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var created = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(JsonValueKind.Null, created.GetProperty("partNumber").ValueKind);
    }
}
