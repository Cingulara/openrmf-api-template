using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Moq;
using NATS.Client.Core;
using openrmf_templates_api;
using openrmf_templates_api.Models;
using Swashbuckle.AspNetCore.Swagger;
using Xunit;

namespace tests;

public class StartupTests
{
    [Fact]
    public async Task Startup_ConfiguresSwaggerAndSharedNatsClient()
    {
        var previous = Environment.GetEnvironmentVariable("JWTAUTHORITY");
        Environment.SetEnvironmentVariable("JWTAUTHORITY", "http://localhost");
        try
        {
            var services = new ServiceCollection();
            services.AddLogging();
            var environment = new Mock<IWebHostEnvironment>();
            environment.SetupGet(e => e.ApplicationName).Returns(typeof(Startup).Assembly.GetName().Name);
            environment.SetupGet(e => e.ContentRootFileProvider).Returns(new NullFileProvider());
            services.AddSingleton(environment.Object);
            new Startup(new ConfigurationBuilder().Build()).ConfigureServices(services);
            var client = new Mock<INatsClient>();
            services.AddSingleton(client.Object);
            await using var provider = services.BuildServiceProvider();

            Assert.Same(client.Object, provider.GetRequiredService<IOptions<NATSServer>>().Value.connection);
            var hostService = provider.GetServices<IHostedService>().Single(service => service.GetType().Name == "NATSConnectionService");
            await hostService.StartAsync(TestContext.Current.CancellationToken);
            client.Verify(c => c.ConnectAsync(), Times.Once);

            var document = provider.GetRequiredService<ISwaggerProvider>().GetSwagger("v1");
            Assert.Equal("OpenRMF Template API", document.Info.Title);
            Assert.NotEmpty(document.Paths);
        }
        finally
        {
            Environment.SetEnvironmentVariable("JWTAUTHORITY", previous);
        }
    }
}
