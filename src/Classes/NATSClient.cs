// Copyright (c) Cingulara LLC 2025 and Tutela LLC 2025. All rights reserved.
// Licensed under the GNU GENERAL PUBLIC LICENSE Version 3, 29 June 2007 license. See LICENSE file in the project root for full license information.

using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using NATS.Net;
using NATS.Client.Core;
using openrmf_templates_api.Models;
using Newtonsoft.Json;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Hosting;

namespace openrmf_templates_api.Classes
{
    public static class NATSClient
    {

        #region NATS Setup
        // add the options for the server, reconnecting, and the handler events
        public static NatsOpts GetNATSOptions()
        {
            var opts = new NatsOpts
            {
                Url = Environment.GetEnvironmentVariable("NATSSERVERURL"),
                // Keep trying to reconnect forever
                MaxReconnectRetry = -1,
                // Wait 2 seconds between reconnect attempts
                ReconnectWaitMax = TimeSpan.FromSeconds(2),
                Name = "openrmf-api-template"
            };

            return opts;
        }

        public static NatsClient GetNATSClient() {
            NatsClient natsClient = new NatsClient(GetNATSOptions());
            var connection = natsClient.Connection;
            var hasConnected = 0;

            connection.ServerError += async (sender, args) =>
            {
                Console.WriteLine($"NATS server error: {args.Error}");
                await Task.CompletedTask;
            };

            connection.ConnectionOpened += async (sender, args) =>
            {
                var eventName = Interlocked.Exchange(ref hasConnected, 1) == 0
                    ? "Connection opened"
                    : "Connection reconnected";
                Console.WriteLine($"NATS {eventName}: {args}");
                await Task.CompletedTask;
            };

            connection.ConnectionDisconnected += async (sender, args) =>
            {
                Console.WriteLine($"NATS connection disconnected: {args}");
                await Task.CompletedTask;
            };

            connection.ReconnectFailed += async (sender, args) =>
            {
                Console.WriteLine($"NATS reconnect attempt failed: {args}");
                await Task.CompletedTask;
            };
            return natsClient;
        }
        #endregion

        /// <summary>
        /// Return a single checklist based on the unique ID.
        /// </summary>
        /// <param name="client">The shared NATS client.</param>
        /// <param name="systemGroupId">The system ID for the checklist to return.</param>
        /// <param name="artifactId">The checklist ID for the checklist to return.</param>
        /// <returns></returns>
        public static async Task<Artifact> GetCurrentChecklist(INatsClient client, string systemGroupId, string artifactId)
        {
            var reply = await client.RequestAsync<byte[], byte[]>(
                "openrmf.system.checklists.read", Encoding.UTF8.GetBytes(systemGroupId),
                replyOpts: new NatsSubOpts { Timeout = TimeSpan.FromSeconds(30) });
            reply.EnsureSuccess();
            if (reply.Data == null)
                throw new InvalidDataException("The checklist list response had no data.");

            var arts = JsonConvert.DeserializeObject<List<Artifact>>(Compression.DecompressString(Encoding.UTF8.GetString(reply.Data)))
                ?? throw new JsonSerializationException("The checklist list response was null.");
            var matchingArtifact = arts.FirstOrDefault(art => art.InternalId == artifactId);
            if (matchingArtifact == null)
                return null;

            reply = await client.RequestAsync<byte[], byte[]>(
                "openrmf.checklist.read", Encoding.UTF8.GetBytes(matchingArtifact.InternalId.ToString()),
                replyOpts: new NatsSubOpts { Timeout = TimeSpan.FromSeconds(3) });
            reply.EnsureSuccess();
            if (reply.Data == null)
                throw new InvalidDataException("The checklist response had no data.");

            var artifact = JsonConvert.DeserializeObject<Artifact>(Compression.DecompressString(Encoding.UTF8.GetString(reply.Data)))
                ?? throw new JsonSerializationException("The checklist response was null.");
            artifact.CHECKLIST = ChecklistLoader.LoadChecklist(artifact.rawChecklist);
            return artifact;
        }

    }

    internal sealed class NATSConnectionService : IHostedService
    {
        private readonly INatsClient _client;

        public NATSConnectionService(INatsClient client) => _client = client;

        public async Task StartAsync(CancellationToken cancellationToken) => await _client.ConnectAsync();

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }
}