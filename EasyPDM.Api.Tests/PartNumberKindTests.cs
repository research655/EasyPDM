using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Npgsql;

namespace EasyPDM.Api.Tests;

// D10a (docs/DECISIONS.md V-019): a number's kind matches the item type -- PRT, CBL and WIR only
// on parts, SUB and ASY only on assemblies. V-017: creating a made item in the web app takes the
// next vault number of the kind the user picked, and the web app shows that number (PRT-####)
// in place of EasyPDM's prefix-plus-count number.
[Collection("EasyPDM database")]
public class PartNumberKindTests
{
    private static readonly string[] PartKinds = ["PRT", "CBL", "WIR"];
    private static readonly string[] AssemblyKinds = ["SUB", "ASY"];

    private static async Task<HttpClient> AdminAsync(EasyPDMWebApplicationFactory factory)
    {
        var client = factory.CreateClient();
        await client.LoginAsync("admin", "admin");
        return client;
    }

    private static async Task<string> ReserveOneAsync(HttpClient client, string kind)
    {
        var response = await client.PostAsJsonAsync("/api/part-numbers/reserve", new { kind, count = 1 });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        return body.GetProperty("partNumbers")[0].GetString()!;
    }

    private static int NumberOf(string partNumber) => int.Parse(partNumber[4..]);

    private static Task<HttpResponseMessage> CreateAsync(HttpClient client, Guid projectId, string name, string itemType,
        string? partNumber = null, string? partNumberKind = null, Guid? parentId = null) =>
        client.PostAsJsonAsync($"/api/projects/{projectId}/nodes", new
        {
            name,
            itemType,
            properties = (object?)null,
            parentId,
            partNumber,
            partNumberKind,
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

    // ---- D10a: kind matches item type -------------------------------------------------------

    [Fact]
    public async Task Create_refuses_a_number_whose_kind_does_not_match_the_item_type()
    {
        await using var factory = new EasyPDMWebApplicationFactory();
        using var client = await AdminAsync(factory);
        var projectId = await client.CreateProjectAsync($"D10 {Guid.NewGuid()}");

        foreach (var (kinds, itemType) in new[] { (PartKinds, "assembly"), (AssemblyKinds, "part") })
        {
            foreach (var kind in kinds)
            {
                var pn = await ReserveOneAsync(client, kind);
                var name = $"Mismatch {kind} {Guid.NewGuid()}";

                var response = await CreateAsync(client, projectId, name, itemType, partNumber: pn);

                Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
                var message = await response.Content.ReadAsStringAsync();
                Assert.Contains(pn, message);
                Assert.Contains(itemType == "part" ? "PRT, CBL or WIR" : "SUB or ASY", message);
                Assert.Equal(0, await CountItemsNamedAsync(name));
                // The refusal did not use the number up.
                Assert.Equal(JsonValueKind.Null, (await LookupAsync(client, pn)).GetProperty("usedAt").ValueKind);
            }
        }
    }

    [Fact]
    public async Task Create_accepts_every_kind_on_its_own_item_type()
    {
        await using var factory = new EasyPDMWebApplicationFactory();
        using var client = await AdminAsync(factory);
        var projectId = await client.CreateProjectAsync($"D10 {Guid.NewGuid()}");

        foreach (var (kinds, itemType) in new[] { (PartKinds, "part"), (AssemblyKinds, "assembly") })
        {
            foreach (var kind in kinds)
            {
                var pn = await ReserveOneAsync(client, kind);
                var response = await CreateAsync(client, projectId, $"Match {kind} {Guid.NewGuid()}", itemType, partNumber: pn);
                Assert.Equal(HttpStatusCode.Created, response.StatusCode);
            }
        }
    }

    [Fact]
    public async Task The_database_refuses_a_mismatched_kind_for_every_writer()
    {
        await using var factory = new EasyPDMWebApplicationFactory();
        using var client = await AdminAsync(factory);
        var projectId = await client.CreateProjectAsync($"D10 {Guid.NewGuid()}");
        var assemblyId = await client.CreateNodeAsync(projectId, $"Frame {Guid.NewGuid()}", "assembly");
        var pn = await ReserveOneAsync(client, "PRT");

        await using var conn = new NpgsqlConnection(EasyPDMWebApplicationFactory.ConnectionString);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand("UPDATE items SET part_number = @pn WHERE id = @id;", conn);
        cmd.Parameters.AddWithValue("pn", pn);
        cmd.Parameters.AddWithValue("id", assemblyId);

        var ex = await Assert.ThrowsAsync<PostgresException>(() => cmd.ExecuteNonQueryAsync());
        Assert.Equal("items_part_number_kind", ex.ConstraintName);
    }

    // ---- V-017: the web app takes the next number of a picked kind --------------------------

    [Fact]
    public async Task Create_with_a_kind_takes_the_next_number_of_that_kind_for_the_user()
    {
        await using var factory = new EasyPDMWebApplicationFactory();
        using var admin = await AdminAsync(factory);
        var projectId = await admin.CreateProjectAsync($"V-017 {Guid.NewGuid()}");
        var username = $"web-{Guid.NewGuid():N}"[..20];
        var userId = await admin.CreateUserAsync(username, "haslo123");
        await admin.GrantProjectAccessAsync(projectId, userId);
        using var engineer = factory.CreateClient();
        await engineer.LoginAsync(username, "haslo123");

        foreach (var (kind, itemType) in new[] { ("CBL", "part"), ("SUB", "assembly"), ("PRT", "part") })
        {
            var before = NumberOf(await ReserveOneAsync(admin, kind));

            var response = await CreateAsync(engineer, projectId, $"Web {kind} {Guid.NewGuid()}", itemType, partNumberKind: kind);

            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
            var created = await response.Content.ReadFromJsonAsync<JsonElement>();
            var pn = created.GetProperty("partNumber").GetString()!;
            Assert.Equal($"{kind}-{before + 1:D4}", pn);
            var itemId = created.GetProperty("id").GetGuid();

            var record = await LookupAsync(admin, pn);
            Assert.Equal(userId, record.GetProperty("reservedById").GetGuid());
            Assert.Equal(username, record.GetProperty("reservedByName").GetString());
            Assert.NotEqual(JsonValueKind.Null, record.GetProperty("usedAt").ValueKind);
            Assert.Equal(itemId, record.GetProperty("itemId").GetGuid());
        }
    }

    [Fact]
    public async Task Create_with_a_bad_kind_is_refused_and_takes_no_number()
    {
        await using var factory = new EasyPDMWebApplicationFactory();
        using var client = await AdminAsync(factory);
        var projectId = await client.CreateProjectAsync($"V-017 {Guid.NewGuid()}");
        var pn = await ReserveOneAsync(client, "WIR");

        var refused = new (string ItemType, string Kind, string? PartNumber)[]
        {
            ("assembly", "PRT", null),   // part kind on an assembly (D10a)
            ("part", "ASY", null),       // assembly kind on a part (D10a)
            ("part", "MFR", null),       // no vault items for bought parts (V-012)
            ("part", "prt", null),
            ("folder", "PRT", null),     // only made items carry a number
            ("file", "PRT", null),
            ("part", "WIR", pn),         // a number and a kind at once: which one wins is unclear
        };
        foreach (var (itemType, kind, partNumber) in refused)
        {
            var name = $"Refused {itemType} {kind} {Guid.NewGuid()}";
            var response = await CreateAsync(client, projectId, name, itemType, partNumber: partNumber, partNumberKind: kind);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.Equal(0, await CountItemsNamedAsync(name));
        }

        // None of the refusals moved a counter or used the reserved number.
        foreach (var kind in new[] { "PRT", "ASY" })
        {
            var a = NumberOf(await ReserveOneAsync(client, kind));
            var b = NumberOf(await ReserveOneAsync(client, kind));
            Assert.Equal(a + 1, b);
        }
        Assert.Equal(NumberOf(pn) + 1, NumberOf(await ReserveOneAsync(client, "WIR")));
        Assert.Equal(JsonValueKind.Null, (await LookupAsync(client, pn)).GetProperty("usedAt").ValueKind);
    }

    [Fact]
    public async Task Create_with_a_kind_whose_numbers_ran_out_is_refused_and_creates_nothing()
    {
        await using var factory = new EasyPDMWebApplicationFactory();
        using var client = await AdminAsync(factory);
        var projectId = await client.CreateProjectAsync($"V-017 {Guid.NewGuid()}");
        await ReserveOneAsync(client, "WIR");

        await using var conn = new NpgsqlConnection(EasyPDMWebApplicationFactory.ConnectionString);
        await conn.OpenAsync();
        int original;
        await using (var read = new NpgsqlCommand("SELECT last_number FROM part_number_counters WHERE kind = 'WIR';", conn))
            original = (int)(await read.ExecuteScalarAsync())!;
        try
        {
            await using (var set = new NpgsqlCommand("UPDATE part_number_counters SET last_number = 9999 WHERE kind = 'WIR';", conn))
                await set.ExecuteNonQueryAsync();

            var name = $"Wire {Guid.NewGuid()}";
            var response = await CreateAsync(client, projectId, name, "part", partNumberKind: "WIR");

            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
            Assert.Equal(0, await CountItemsNamedAsync(name));
        }
        finally
        {
            await using var restore = new NpgsqlCommand("UPDATE part_number_counters SET last_number = @n WHERE kind = 'WIR';", conn);
            restore.Parameters.AddWithValue("n", original);
            await restore.ExecuteNonQueryAsync();
        }
    }

    [Fact]
    public async Task Duplicating_a_vault_numbered_item_takes_the_next_number_of_its_kind()
    {
        await using var factory = new EasyPDMWebApplicationFactory();
        using var client = await AdminAsync(factory);
        var projectId = await client.CreateProjectAsync($"V-017 {Guid.NewGuid()}");

        var created = await (await CreateAsync(client, projectId, $"Harness {Guid.NewGuid()}", "part", partNumberKind: "CBL"))
            .Content.ReadFromJsonAsync<JsonElement>();
        var sourceId = created.GetProperty("id").GetGuid();
        var sourcePn = created.GetProperty("partNumber").GetString()!;

        var copyResponse = await client.PostAsJsonAsync($"/api/items/{sourceId}/duplicate", new { });
        Assert.Equal(HttpStatusCode.Created, copyResponse.StatusCode);
        var copy = await copyResponse.Content.ReadFromJsonAsync<JsonElement>();
        var copyPn = copy.GetProperty("partNumber").GetString()!;

        Assert.StartsWith("CBL-", copyPn);
        Assert.True(NumberOf(copyPn) > NumberOf(sourcePn));
        var record = await LookupAsync(client, copyPn);
        Assert.Equal(copy.GetProperty("id").GetGuid(), record.GetProperty("itemId").GetGuid());
        // The original keeps its own number.
        Assert.Equal(sourceId, (await LookupAsync(client, sourcePn)).GetProperty("itemId").GetGuid());

        // A copy of an item without a vault number gets none, as before.
        var oldId = await client.CreateNodeAsync(projectId, $"Old {Guid.NewGuid()}", "part");
        var oldCopy = await (await client.PostAsJsonAsync($"/api/items/{oldId}/duplicate", new { }))
            .Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(JsonValueKind.Null, oldCopy.GetProperty("partNumber").ValueKind);
    }

    // ---- V-017: PRT-#### is what the web app shows -------------------------------------------

    [Fact]
    public async Task A_vault_numbered_item_shows_its_part_number_everywhere_the_web_app_reads()
    {
        await using var factory = new EasyPDMWebApplicationFactory();
        using var client = await AdminAsync(factory);
        var projectId = await client.CreateProjectAsync($"V-017 {Guid.NewGuid()}");

        var asyName = $"Frame {Guid.NewGuid()}";
        var asyResponse = await CreateAsync(client, projectId, asyName, "assembly", partNumberKind: "ASY");
        Assert.Equal(HttpStatusCode.Created, asyResponse.StatusCode);
        var asy = await asyResponse.Content.ReadFromJsonAsync<JsonElement>();
        var asyId = asy.GetProperty("id").GetGuid();
        var asyPn = asy.GetProperty("partNumber").GetString()!;
        Assert.Equal(asyPn, asy.GetProperty("itemNumberLabel").GetString());
        Assert.Equal($"{asyPn}({asyName})", asy.GetProperty("recordName").GetString());

        var prtName = $"Bracket {Guid.NewGuid()}";
        var prtResponse = await CreateAsync(client, projectId, prtName, "part", partNumberKind: "PRT", parentId: asyId);
        Assert.Equal(HttpStatusCode.Created, prtResponse.StatusCode);
        var prt = await prtResponse.Content.ReadFromJsonAsync<JsonElement>();
        var prtId = prt.GetProperty("id").GetGuid();
        var prtPn = prt.GetProperty("partNumber").GetString()!;

        // An item made the old way keeps EasyPDM's own number.
        var oldId = await client.CreateNodeAsync(projectId, $"Old part {Guid.NewGuid()}", "part");

        void AssertShowsPartNumber(JsonElement row, string pn, string name)
        {
            Assert.Equal(pn, row.GetProperty("itemNumberLabel").GetString());
            Assert.Equal($"{pn}({name})", row.GetProperty("recordName").GetString());
            Assert.Equal(pn, row.GetProperty("partNumber").GetString());
        }

        // Item panel.
        var detail = await (await client.GetAsync($"/api/items/{prtId}")).Content.ReadFromJsonAsync<JsonElement>();
        AssertShowsPartNumber(detail, prtPn, prtName);

        // Project tree and "Whole database" list.
        var list = await (await client.GetAsync($"/api/items?projectId={projectId}")).Content.ReadFromJsonAsync<JsonElement>();
        var rows = list.EnumerateArray().ToDictionary(e => e.GetProperty("id").GetGuid());
        AssertShowsPartNumber(rows[asyId], asyPn, asyName);
        AssertShowsPartNumber(rows[prtId], prtPn, prtName);
        Assert.Equal(JsonValueKind.Null, rows[oldId].GetProperty("partNumber").ValueKind);
        var oldLabel = rows[oldId].GetProperty("itemNumberLabel").GetString();
        Assert.False(string.IsNullOrEmpty(oldLabel));
        Assert.DoesNotContain(PartKinds.Concat(AssemblyKinds), k => oldLabel!.StartsWith(k + "-"));

        // Search finds it by the part number.
        var found = await (await client.GetAsync($"/api/items?search={prtPn}")).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Contains(found.EnumerateArray(), e => e.GetProperty("id").GetGuid() == prtId);

        // Children of the assembly (tree expand, BOM tab).
        var children = await (await client.GetAsync($"/api/items/{asyId}/children")).Content.ReadFromJsonAsync<JsonElement>();
        AssertShowsPartNumber(children.EnumerateArray().Single().GetProperty("item"), prtPn, prtName);

        // Where used.
        var usedIn = await (await client.GetAsync($"/api/items/{prtId}/used-in")).Content.ReadFromJsonAsync<JsonElement>();
        var parent = usedIn.EnumerateArray().Single();
        Assert.Equal(asyPn, parent.GetProperty("itemNumberLabel").GetString());
        Assert.Equal($"{asyPn}({asyName})", parent.GetProperty("recordName").GetString());
    }
}
