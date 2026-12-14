using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using RemoteControl.Core;

namespace RemoteControl.Extensions.Tests;

public sealed class McpHttpEndpointTests
{
    private static int FreePort()
    {
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        int port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        return port;
    }

    [Fact]
    public async Task Requires_the_token_and_answers_json_rpc_over_loopback_http()
    {
        int port = FreePort();
        using var endpoint = new McpHttpEndpoint(line => Task.FromResult(line.Contains("notifications/", StringComparison.Ordinal) ? null : "{\"echo\":" + line + "}"), port, "secret", AppLog.Default);
        endpoint.Start();
        using var client = new HttpClient();
        using var anonymous = new HttpRequestMessage(HttpMethod.Post, endpoint.Address) { Content = new StringContent("{}", Encoding.UTF8, "application/json") };
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.SendAsync(anonymous)).StatusCode);
        using var wrong = new HttpRequestMessage(HttpMethod.Post, endpoint.Address) { Content = new StringContent("{}", Encoding.UTF8, "application/json") };
        wrong.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "other");
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.SendAsync(wrong)).StatusCode);
        using var good = new HttpRequestMessage(HttpMethod.Post, endpoint.Address) { Content = new StringContent("{\"id\":1}", Encoding.UTF8, "application/json") };
        good.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "secret");
        HttpResponseMessage answer = await client.SendAsync(good);
        Assert.Equal(HttpStatusCode.OK, answer.StatusCode);
        Assert.Equal("{\"echo\":{\"id\":1}}", await answer.Content.ReadAsStringAsync());
        using var notification = new HttpRequestMessage(HttpMethod.Post, endpoint.Address) { Content = new StringContent("{\"method\":\"notifications/initialized\"}", Encoding.UTF8, "application/json") };
        notification.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "secret");
        Assert.Equal(HttpStatusCode.Accepted, (await client.SendAsync(notification)).StatusCode);
        using var read = new HttpRequestMessage(HttpMethod.Get, endpoint.Address);
        read.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "secret");
        Assert.Equal(HttpStatusCode.MethodNotAllowed, (await client.SendAsync(read)).StatusCode);
        using var browser = new HttpRequestMessage(HttpMethod.Post, endpoint.Address) { Content = new StringContent("{}", Encoding.UTF8, "application/json") };
        browser.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "secret");
        browser.Headers.Add("Origin", "http://evil.example");
        Assert.Equal(HttpStatusCode.Forbidden, (await client.SendAsync(browser)).StatusCode);
    }
}
