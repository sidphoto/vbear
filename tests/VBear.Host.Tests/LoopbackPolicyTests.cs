using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using VBear.Host;

namespace VBear.Host.Tests;

public class LoopbackPolicyTests
{
    private static IConfiguration Config(params (string Key, string Value)[] items) =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(items.ToDictionary(i => i.Key, i => (string?)i.Value))
            .Build();

    [Fact]
    public void Nothing_configured_defaults_to_loopback_port_zero()
    {
        Assert.Equal(["http://127.0.0.1:0"], LoopbackPolicy.Resolve(Config()));
    }

    [Theory]
    [InlineData("http://127.0.0.1:5080")]
    [InlineData("http://127.0.0.1:0")]
    [InlineData("http://127.0.0.1:5080;http://127.0.0.1:5081")]
    public void Loopback_urls_are_accepted(string urls)
    {
        var resolved = LoopbackPolicy.Resolve(Config(("urls", urls)));
        Assert.Equal(urls.Split(';'), resolved);
    }

    [Theory]
    [InlineData("http://0.0.0.0:5000")]
    [InlineData("http://+:5000")]
    [InlineData("http://*:5000")]
    [InlineData("http://localhost:5000")]
    [InlineData("http://192.168.1.5:5000")]
    [InlineData("http://[::]:5000")]
    [InlineData("http://[::1]:5000")]
    [InlineData("http://example.com:5000")]
    [InlineData("unix:/tmp/vbear.sock")]
    [InlineData("http://127.0.0.1:5000;http://0.0.0.0:5001")]
    public void Non_loopback_urls_are_refused(string urls)
    {
        Assert.Throws<ListenAddressException>(() => LoopbackPolicy.Resolve(Config(("urls", urls))));
    }

    [Theory]
    [InlineData("http_ports")]
    [InlineData("https_ports")]
    public void Port_only_bindings_are_refused_because_they_bind_every_interface(string key)
    {
        Assert.Throws<ListenAddressException>(() => LoopbackPolicy.Resolve(Config((key, "5000"))));
    }

    [Fact]
    public void Kestrel_endpoint_on_a_non_loopback_host_is_refused()
    {
        var config = Config(("Kestrel:Endpoints:Public:Url", "http://0.0.0.0:5000"));
        Assert.Throws<ListenAddressException>(() => LoopbackPolicy.Resolve(config));
    }

    [Fact]
    public void Kestrel_endpoint_without_a_url_is_refused()
    {
        var config = Config(("Kestrel:Endpoints:Odd:Protocols", "Http1"));
        Assert.Throws<ListenAddressException>(() => LoopbackPolicy.Resolve(config));
    }

    [Fact]
    public void Urls_from_the_real_host_configuration_are_checked_too()
    {
        // --urls on the command line goes through the same host configuration as ASPNETCORE_URLS.
        var app = StudioApp.Build(["--urls", "http://0.0.0.0:5000"]);
        Assert.Throws<ListenAddressException>(() => LoopbackPolicy.Resolve(app.Configuration));

        var ok = StudioApp.Build(["--urls", "http://127.0.0.1:5000"]);
        Assert.Equal(["http://127.0.0.1:5000"], LoopbackPolicy.Resolve(ok.Configuration));
    }

    [Fact]
    public void Bound_addresses_are_rechecked_after_start()
    {
        Assert.Throws<ListenAddressException>(() => LoopbackPolicy.EnsureLoopbackOnly(["http://0.0.0.0:5000"]));
        LoopbackPolicy.EnsureLoopbackOnly(["http://127.0.0.1:61234"]);
    }

    [Fact]
    public void Default_appsettings_only_allow_loopback_host_names()
    {
        var app = StudioApp.Build([]);
        Assert.Equal("127.0.0.1;localhost", app.Configuration["AllowedHosts"]);
    }

    [Fact]
    public void Headless_flag_does_not_swallow_the_following_urls_argument()
    {
        var (headless, hostArgs) = StudioApp.ParseArgs(["--headless", "--urls", "http://0.0.0.0:5000"]);
        Assert.True(headless);
        Assert.Equal(["--urls", "http://0.0.0.0:5000"], hostArgs);

        var app = StudioApp.Build(hostArgs);
        Assert.Throws<ListenAddressException>(() => LoopbackPolicy.Resolve(app.Configuration));
    }

    [Fact]
    public void Host_filtering_is_set_in_code_so_it_does_not_depend_on_the_working_directory()
    {
        var app = StudioApp.Build([]);
        var options = app.Services.GetRequiredService<Microsoft.Extensions.Options.IOptions<Microsoft.AspNetCore.HostFiltering.HostFilteringOptions>>().Value;
        Assert.Equal(["127.0.0.1", "localhost"], options.AllowedHosts);
    }
}
