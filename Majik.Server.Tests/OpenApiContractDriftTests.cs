using System.Text.Json;
using System.Text.Json.Nodes;
using FluentAssertions;
using Majik.TestSupport;
using Microsoft.AspNetCore.Mvc.Testing;
using Xunit;

namespace Majik.Server.Tests;

/// <summary>
/// Contract-drift gate. Majik.Server emits its OpenAPI document at
/// <c>/openapi/v1.json</c>; the portal commits that snapshot
/// (<c>majik.portal/openapi.json</c>) and regenerates its typed client from
/// it via <c>npm run openapi</c>. Nothing on the portal side verifies the
/// committed snapshot still matches what the server emits, so a server DTO /
/// event / endpoint change with a forgotten <c>npm run openapi</c> builds
/// green against a stale contract and only breaks at runtime.
///
/// This test pins the emitted contract to a snapshot checked into this repo
/// (<c>Majik.Server.Tests/Snapshots/openapi/</c>). Any change that alters the
/// contract fails CI here — at PR time, in one repo — until the snapshot is
/// regenerated. The snapshot is one file for each schema and each path, plus
/// <c>document.json</c> for the rest, so that changes to different parts of the
/// contract never meet in one file (#4898). See <c>docs/reference/server-contract.md</c>.
/// </summary>
[Trait("Category", "Guard")]
public sealed class OpenApiContractDriftTests : IClassFixture<WebApplicationFactory<Program>>
{
    // Resolved relative to the source file so the snapshot is read from the
    // repo working tree (not the copy under bin/), keeping "regenerate" an
    // in-place write.
    private static readonly string SnapshotFolder = Path.Combine(
        SourceDirectory(), "Snapshots", "openapi");

    private readonly WebApplicationFactory<Program> _factory;

    public OpenApiContractDriftTests(WebApplicationFactory<Program> factory) =>
        // "Testing" env wires the test auth handler stand-ins; the OpenAPI
        // document itself is environment-independent.
        _factory = factory.WithWebHostBuilder(b => b.UseSetting(
            "environment", "Testing"));

    [Fact]
    public async Task EmittedOpenApiDocument_MatchesCommittedSnapshot()
    {
        var emitted = Split(await FetchEmittedContractAsync());

        // MAJIK_REGEN_OPENAPI=1 rewrites the committed snapshot from the emitted
        // document. Never set in CI, so the gate still fails on unintended drift.
        if (Environment.GetEnvironmentVariable("MAJIK_REGEN_OPENAPI") == "1")
        {
            FolderSnapshot.Write(SnapshotFolder, emitted);
        }

        var differences = FolderSnapshot.Differences(SnapshotFolder, emitted);
        differences.Should().BeEmpty(
            $"the server's emitted OpenAPI contract drifted from {SnapshotFolder}. If the change is intended, " +
            "regenerate with `MAJIK_REGEN_OPENAPI=1 tools/test-slot.sh -- dotnet test Majik.Server.Tests --filter " +
            "\"FullyQualifiedName~OpenApiContractDriftTests\"` and review the diff");
    }

    /// <summary>
    /// The document as the snapshot's files: <c>schemas/&lt;name&gt;.json</c>,
    /// <c>paths/&lt;path&gt;.json</c> and <c>document.json</c> with everything
    /// else. Nothing of the document is left out, so any change to it changes a
    /// file.
    /// </summary>
    private static IReadOnlyDictionary<string, string> Split(JsonObject document)
    {
        var files = new Dictionary<string, string>(StringComparer.Ordinal);

        var schemas = (JsonObject)document["components"]!["schemas"]!;
        foreach (var (name, schema) in schemas)
        {
            files.Add($"schemas/{name}.json", Serialize(schema!));
        }

        // The path is kept as the key inside the file; "/" cannot be in a name.
        foreach (var (path, item) in (JsonObject)document["paths"]!)
        {
            files.Add(
                $"paths/{path.Trim('/').Replace('/', '~')}.json",
                Serialize(new JsonObject { [path] = item!.DeepClone() }));
        }

        ((JsonObject)document["components"]!).Remove("schemas");
        document.Remove("paths");
        files.Add("document.json", Serialize(document));
        return files;
    }

    private static string Serialize(JsonNode node) =>
        node.ToJsonString(new JsonSerializerOptions { WriteIndented = true, NewLine = "\n" }) + "\n";

    /// <summary>
    /// GET the exact document the portal consumes, then canonicalize it.
    /// We hit <c>/openapi/v1.json</c> on the in-process test host rather than
    /// reading the build-time document so the gate covers the same bytes the
    /// portal's <c>openapi:fetch</c> curl would receive.
    /// </summary>
    private async Task<JsonObject> FetchEmittedContractAsync()
    {
        using var client = _factory.CreateClient();
        var resp = await client.GetAsync("/openapi/v1.json");
        resp.EnsureSuccessStatusCode();
        var json = await resp.Content.ReadAsStringAsync();
        return Normalize(JsonNode.Parse(json)!);
    }

    /// <summary>
    /// Canonical form: object keys sorted recursively, and fields that vary by
    /// host or build but are not part of the type contract removed.
    /// </summary>
    private static JsonObject Normalize(JsonNode root)
    {
        // The `servers` block is the request host the document was generated
        // against (localhost under test, the Render URL in prod) — volatile,
        // not contractual.
        var obj = (JsonObject)root;
        obj.Remove("servers");

        // `info.version` is a release stamp, not part of the type surface.
        if (obj["info"] is JsonObject info)
        {
            info.Remove("version");
        }

        return (JsonObject)SortKeys(obj);
    }

    private static JsonNode SortKeys(JsonNode node)
    {
        switch (node)
        {
            case JsonObject o:
            {
                var result = new JsonObject();
                foreach (var key in o.Select(kvp => kvp.Key)
                             .OrderBy(k => k, StringComparer.Ordinal))
                {
                    var child = o[key];
                    result[key] = child is null
                        ? null
                        : SortKeys(child.DeepClone());
                }

                return result;
            }
            case JsonArray a:
            {
                var result = new JsonArray();
                foreach (var item in a)
                {
                    result.Add(item is null ? null : SortKeys(item.DeepClone()));
                }

                return result;
            }
            default:
                return node.DeepClone();
        }
    }

    private static string SourceDirectory([System.Runtime.CompilerServices.CallerFilePath] string path = "") =>
        Path.GetDirectoryName(path)!;
}
