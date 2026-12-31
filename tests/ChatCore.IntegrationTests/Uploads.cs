using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;

namespace ChatCore.IntegrationTests;

/// <summary>Uploads files as a browser does it: ask for a form, send the file to the storage, report it.</summary>
internal sealed class Uploads(TestSystem system, RoleHost api)
{
    private static readonly HttpClient _browser = new();

    public RoleHost Api => api;

    /// <summary>The answer to the report: AttachmentInfo.</summary>
    public async Task<JsonElement> UploadAsync(
        User user, byte[] file, string mime, string purpose = "message", string name = "x")
    {
        using var created = await system.CallAsync(
            HttpMethod.Post, "/v1/attachments", user, new { name, size_bytes = file.Length, mime, purpose }, api: api);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var answer = await FLOW_F02_SendAcrossGateways.ReadAsync(created);
        Assert.Equal(HttpStatusCode.NoContent, await SendAsync(answer.GetProperty("upload"), file));
        var id = answer.GetProperty("attachment").GetProperty("id").GetGuid();
        using var completed = await system.CallAsync(HttpMethod.Post, $"/v1/attachments/{id}/complete", user, api: api);
        Assert.Equal(HttpStatusCode.OK, completed.StatusCode);
        return await FLOW_F02_SendAcrossGateways.ReadAsync(completed);
    }

    /// <summary>Every field of the form, then the file.</summary>
    public static async Task<HttpStatusCode> SendAsync(JsonElement form, byte[] file)
    {
        using var body = new MultipartFormDataContent();
        foreach (var field in form.GetProperty("fields").EnumerateObject())
        {
            body.Add(new StringContent(field.Value.GetString()!), field.Name);
        }

        var content = new ByteArrayContent(file);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        body.Add(content, "file", "x");
        using var response = await _browser.PostAsync(
            new Uri(form.GetProperty("url").GetString()!), body, TestContext.Current.CancellationToken);
        return response.StatusCode;
    }
}
