using KanbanTasker.Api.Auth;
using KanbanTasker.Api.Mcp.BrowserUi;
using Microsoft.AspNetCore.Http;

namespace KanbanTasker.Api.Tests;

public class ExternalAppReturnPageTests
{
    [Fact]
    public void NativeRedirect_BindsStyleAndScriptToOneFreshNoncePerResponse()
    {
        var url = $"{PackageDefaults.Scheme}://auth/complete";
        var target = url + "?result=ok&info=%22";
        var first = new DefaultHttpContext().Response;
        var second = new DefaultHttpContext().Response;
        var page = ExternalAppReturnPage.Create(first, target, [url]);
        ExternalAppReturnPage.Create(second, target, [url]);
        var policy = first.Headers.ContentSecurityPolicy.ToString();
        Assert.NotEqual(second.Headers.ContentSecurityPolicy.ToString(), policy);
        Assert.DoesNotContain("unsafe-inline", policy);
        var nonce = policy.Split("script-src 'nonce-")[1].Split('\'')[0];
        Assert.Equal(16, Convert.FromBase64String(nonce).Length);
        Assert.Contains($"style-src 'nonce-{nonce}'", policy);
        Assert.Contains($"<script nonce=\"{nonce}\">", page);
        Assert.Contains($"<style nonce=\"{nonce}\">", page);
        Assert.Contains("href=\"" + url + "?result=ok&amp;info=%22\"", page);
        Assert.Contains("no-store", first.Headers.CacheControl.ToString());
        Assert.Equal("no-referrer", first.Headers["Referrer-Policy"].ToString());
        Assert.Throws<ArgumentException>(() => ExternalAppReturnPage.Create(first, url + "/wrong", [url]));
    }

    [Fact]
    public void BrowserUiFileGuard_ValidatesTheOpenFileAndItsLength()
    {
        if (!OperatingSystem.IsWindows() && !OperatingSystem.IsLinux()) return;
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllBytes(path, [1, 2]);
            using var handle = File.OpenHandle(path);
            Assert.True(McpBrowserUiFileGuard.IsRegularSingleLink(handle, 2));
            Assert.False(McpBrowserUiFileGuard.IsRegularSingleLink(handle, 3));
        }
        finally { File.Delete(path); }
    }
}
