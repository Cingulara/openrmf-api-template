using System;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Moq;
using NATS.Client.Core;
using Newtonsoft.Json;
using openrmf_templates_api.Classes;
using tests.TestData;
using Xunit;

namespace tests.Classes;

public class NATSClientTests
{
    [Fact]
    public async Task GetCurrentChecklist_RequestsMatchingArtifactWithExpectedTimeouts()
    {
        var client = new Mock<INatsClient>();
        var artifacts = new[] { new { InternalId = "art" } };
        var artifact = new { InternalId = "art", rawChecklist = XmlSamples.Checklist };
        SetupRequest(client, "openrmf.system.checklists.read", "sys", TimeSpan.FromSeconds(30), artifacts);
        SetupRequest(client, "openrmf.checklist.read", "art", TimeSpan.FromSeconds(3), artifact);

        var result = await NATSClient.GetCurrentChecklist(client.Object, "sys", "art");

        Assert.Equal("art", result.InternalId);
        Assert.NotNull(result.CHECKLIST);
        client.VerifyAll();
    }

    [Fact]
    public async Task GetCurrentChecklist_DoesNotRequestArtifactOutsideSystem()
    {
        var client = new Mock<INatsClient>(MockBehavior.Strict);
        SetupRequest(client, "openrmf.system.checklists.read", "sys", TimeSpan.FromSeconds(30),
            new[] { new { InternalId = "other" } });

        Assert.Null(await NATSClient.GetCurrentChecklist(client.Object, "sys", "art"));
        client.VerifyAll();
    }

    [Fact]
    public async Task GetCurrentChecklist_RejectsEmptyResponse()
    {
        var client = new Mock<INatsClient>();
        client.Setup(c => c.RequestAsync<byte[], byte[]>(
                "openrmf.system.checklists.read", It.IsAny<byte[]>(),
                null, null, null, null, It.IsAny<NatsSubOpts>(), default))
            .Returns(new ValueTask<NatsMsg<byte[]>>(new NatsMsg<byte[]>(
                "openrmf.system.checklists.read", null, 0, null, null, null, default)));

        await Assert.ThrowsAsync<InvalidDataException>(() => NATSClient.GetCurrentChecklist(client.Object, "sys", "art"));
    }

    [Fact]
    public async Task NatsClient_ExchangesCompressedRequestsAndAuditMessages()
    {
        var url = Environment.GetEnvironmentVariable("OPENRMF_TEST_NATS_URL");
        Assert.SkipWhen(string.IsNullOrEmpty(url), "Set OPENRMF_TEST_NATS_URL to an isolated NATS server.");

        var previous = Environment.GetEnvironmentVariable("NATSSERVERURL");
        Environment.SetEnvironmentVariable("NATSSERVERURL", url);
        try
        {
            await using var client = NATSClient.GetNATSClient();
            await using var responder = new NATS.Net.NatsClient(url);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            await using var systems = await responder.Connection.SubscribeCoreAsync<byte[]>("openrmf.system.checklists.read", cancellationToken: timeout.Token);
            await using var checklists = await responder.Connection.SubscribeCoreAsync<byte[]>("openrmf.checklist.read", cancellationToken: timeout.Token);
            await using var audits = await responder.Connection.SubscribeCoreAsync<byte[]>("openrmf.audit.save", cancellationToken: timeout.Token);
            await responder.PingAsync(timeout.Token);

            var request = NATSClient.GetCurrentChecklist(client, "sys", "art");
            var systemsRequest = await systems.Msgs.ReadAsync(timeout.Token);
            Assert.Equal("sys", Encoding.UTF8.GetString(systemsRequest.Data));
            await systemsRequest.ReplyAsync(Compress(new[] { new { InternalId = "art" } }), cancellationToken: timeout.Token);
            var checklistRequest = await checklists.Msgs.ReadAsync(timeout.Token);
            Assert.Equal("art", Encoding.UTF8.GetString(checklistRequest.Data));
            await checklistRequest.ReplyAsync(Compress(new { InternalId = "art", rawChecklist = XmlSamples.Checklist }), cancellationToken: timeout.Token);
            Assert.NotNull((await request.WaitAsync(timeout.Token)).CHECKLIST);

            await client.PublishAsync("openrmf.audit.save", Compress(new { message = "audit" }), cancellationToken: timeout.Token);
            await client.PingAsync(timeout.Token);
            var audit = await audits.Msgs.ReadAsync(timeout.Token);
            Assert.Equal("audit", JsonConvert.DeserializeObject<Newtonsoft.Json.Linq.JObject>(
                Compression.DecompressString(Encoding.UTF8.GetString(audit.Data)))["message"].ToString());
        }
        finally
        {
            Environment.SetEnvironmentVariable("NATSSERVERURL", previous);
        }
    }

    private static byte[] Compress<T>(T value) =>
        Encoding.UTF8.GetBytes(Compression.CompressString(JsonConvert.SerializeObject(value)));

    private static void SetupRequest<T>(Mock<INatsClient> client, string subject, string payload, TimeSpan timeout, T response)
    {
        var data = Compress(response);
        var message = new NatsMsg<byte[]>(subject, null, data.Length, null, data, null, default);
        client.Setup(c => c.RequestAsync<byte[], byte[]>(
                subject, It.Is<byte[]>(bytes => Encoding.UTF8.GetString(bytes) == payload),
                null, null, null, null, It.Is<NatsSubOpts>(options => options.Timeout == timeout), default))
            .Returns(new ValueTask<NatsMsg<byte[]>>(message))
            .Verifiable();
    }
}
