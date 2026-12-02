using System.Net;
using System.Text.Json.Nodes;
using Krevu.Contracts;

namespace Krevu.Api.Tests;

/// <summary>PATCH /api/chats/{id}: rename, pin, archive, remove and restore.</summary>
public class ChatPatchTests
{
    private static async Task<(HttpClient C, Chat Chat)> NewChat(KrevuFactory f)
    {
        var c = f.CreateClient();
        var project = await TestApi.Read<Project>(await c.PostAsync("/api/projects/demo", null));
        var chat = await TestApi.Read<Chat>(await c.PostAsync("/api/chats", TestApi.Body(new JsonObject { ["projectId"] = project.Id, ["prompt"] = "Build a REST API" })));
        return (c, chat);
    }

    private static Task<HttpResponseMessage> Patch(HttpClient c, string id, JsonObject body) => c.PatchAsync($"/api/chats/{id}", TestApi.Body(body));

    [Fact]
    public async Task RenamePinAndArchiveAreStored()
    {
        using var f = new KrevuFactory(record: true);
        var (c, chat) = await NewChat(f);

        var renamed = await TestApi.Read<Chat>(await Patch(c, chat.Id, new JsonObject { ["title"] = "  Auth API  " }));
        Assert.Equal("Auth API", renamed.Title);
        Assert.Equal(chat.UpdatedAt, renamed.UpdatedAt);   // housekeeping does not move the chat in the list

        var pinned = await TestApi.Read<Chat>(await Patch(c, chat.Id, new JsonObject { ["pinned"] = true, ["archived"] = true }));
        Assert.True(pinned.Pinned);
        Assert.True(pinned.Archived);

        var list = await TestApi.Read<ChatList>(await c.GetAsync("/api/chats"));
        var row = Assert.Single(list.Chats);
        Assert.Equal(("Auth API", true, true), (row.Title, row.Pinned, row.Archived));
    }

    [Fact]
    public async Task RemoveHidesTheChatAndRestoreBringsItBack()
    {
        using var f = new KrevuFactory(record: true);
        var (c, chat) = await NewChat(f);

        Assert.True((await Patch(c, chat.Id, new JsonObject { ["removed"] = true })).IsSuccessStatusCode);
        Assert.Empty((await TestApi.Read<ChatList>(await c.GetAsync("/api/chats"))).Chats);
        Assert.Equal(HttpStatusCode.NotFound, (await c.GetAsync($"/api/chats/{chat.Id}")).StatusCode);

        Assert.True((await Patch(c, chat.Id, new JsonObject { ["removed"] = false })).IsSuccessStatusCode);
        Assert.Single((await TestApi.Read<ChatList>(await c.GetAsync("/api/chats"))).Chats);
        Assert.Equal(HttpStatusCode.OK, (await c.GetAsync($"/api/chats/{chat.Id}")).StatusCode);
    }

    [Fact]
    public async Task BadPatchesAreRefused()
    {
        using var f = new KrevuFactory(record: true);
        var (c, chat) = await NewChat(f);
        foreach (var bad in new[] { "{}", """{"title":"  "}""", """{"pinned":"yes"}""", """{"deletedAt":1}""" })
            Assert.Equal(HttpStatusCode.BadRequest, (await c.PatchAsync($"/api/chats/{chat.Id}", TestApi.Body(bad))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Patch(c, "chat_nope", new JsonObject { ["pinned"] = true })).StatusCode);
    }
}
