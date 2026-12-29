using System.Net;
using KanbanTasker.Api.Ai.Region;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace KanbanTasker.Api.Tests;

public sealed class AiRegionAddressTests
{
    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("::1")]
    [InlineData("::ffff:10.0.0.1")]
    [InlineData("192.168.1.12")]
    [InlineData("100.64.0.1")]
    [InlineData("169.254.169.254")]
    [InlineData("203.0.113.12")]
    [InlineData("2001:db8::1")]
    [InlineData("fc00::1")]
    [InlineData("fe80::1")]
    public void Private_reserved_and_documentation_addresses_cannot_identify_country(string address)
    {
        Assert.Null(PublicClientAddress.Normalize(IPAddress.Parse(address)));
    }

    [Theory]
    [InlineData("8.8.8.8", "8.8.8.8")]
    [InlineData("::ffff:8.8.8.8", "8.8.8.8")]
    [InlineData("2606:4700:4700::1111", "2606:4700:4700::1111")]
    public void Public_addresses_are_normalized(string address, string expected)
    {
        Assert.Equal(expected, PublicClientAddress.Normalize(IPAddress.Parse(address))?.ToString());
    }

    [Fact]
    public void Forged_headers_are_never_parsed_by_region_context()
    {
        var options = Options.Create(new AiRegionOptions { IngressVerified = true });
        using var database = new MaxMindCountryDatabase(options, TimeProvider.System, NullLogger<MaxMindCountryDatabase>.Instance);
        var context = new DefaultHttpContext();
        context.Connection.RemoteIpAddress = IPAddress.Loopback;
        context.Request.Headers["X-Forwarded-For"] = "8.8.8.8";
        context.Request.Headers["X-Country-Code"] = "US";
        var region = new HttpAiRegionContext(new HttpContextAccessor { HttpContext = context }, database, options).Resolve();
        Assert.True(region.ResolverAvailable);
        Assert.Null(region.CountryCode);
    }

    [Fact]
    public void Missing_database_cannot_allow_a_public_address()
    {
        using var database = new MaxMindCountryDatabase(Options.Create(new AiRegionOptions()),
            TimeProvider.System, NullLogger<MaxMindCountryDatabase>.Instance);
        Assert.False(database.Lookup(IPAddress.Parse("8.8.8.8")).ResolverAvailable);
    }
}
