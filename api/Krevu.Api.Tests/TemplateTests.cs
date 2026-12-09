using System.Net;
using System.Text.Json.Nodes;
using Krevu.Contracts;

namespace Krevu.Api.Tests;

public sealed class TemplateTests
{
    [Fact]
    public async Task ListsSixBuiltInsHidesBuiltInsWithoutDeletingAndPersistsCustomTemplatesInDataDir()
    {
        using var f = new KrevuFactory(record: true);
        var c = f.CreateClient();

        var initial = await TestApi.Read<TaskTemplateList>(await c.GetAsync("/api/templates"));
        Assert.Equal(6, initial.Templates.Count);
        Assert.All(initial.Templates, t =>
        {
            Assert.True(t.BuiltIn);
            Assert.False(t.Hidden);
        });
        Assert.Contains(initial.Templates, t => t.Slash == "rest-endpoint" && t.Placeholders.Contains("file"));

        // Built-ins cannot be deleted (refused 400), only hidden.
        var delBuiltIn = await c.DeleteAsync("/api/templates/rest-endpoint");
        Assert.Equal(HttpStatusCode.BadRequest, delBuiltIn.StatusCode);

        var hidden = await TestApi.Read<TaskTemplate>(await c.PutAsync("/api/templates/rest-endpoint",
            TestApi.Body(new JsonObject { ["hidden"] = true })));
        Assert.True(hidden.Hidden);
        Assert.True(hidden.BuiltIn);

        // Create, update, and delete a custom template; inspect JSON in DataDir.
        var created = await TestApi.Read<TaskTemplate>(await c.PostAsync("/api/templates", TestApi.Body(new JsonObject
        {
            ["slash"] = "audit-route",
            ["title"] = "Audit route",
            ["body"] = "Review {file} for auth checks and add tests for {route}.",
        })));
        Assert.False(created.BuiltIn);
        Assert.Equal(["file", "route"], created.Placeholders);

        var storeFile = Path.Combine(f.DataDir, "templates.json");
        Assert.True(File.Exists(storeFile));
        Assert.Contains("audit-route", await File.ReadAllTextAsync(storeFile));

        var edited = await TestApi.Read<TaskTemplate>(await c.PutAsync($"/api/templates/{created.Id}", TestApi.Body(new JsonObject
        {
            ["title"] = "Audit HTTP route",
            ["body"] = "Audit {file} strictly.",
        })));
        Assert.Equal("Audit HTTP route", edited.Title);
        Assert.Equal(["file"], edited.Placeholders);

        Assert.Equal(HttpStatusCode.NoContent, (await c.DeleteAsync($"/api/templates/{created.Id}")).StatusCode);
        var final = await TestApi.Read<TaskTemplateList>(await c.GetAsync("/api/templates"));
        Assert.Equal(6, final.Templates.Count);
        Assert.True(final.Templates.Single(t => t.Id == "rest-endpoint").Hidden);
    }
}
