// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.IO;
using System.Net;
using System.Net.Sockets;
using Microsoft.DotNet.Scaffolding.Shared;
using Microsoft.DotNet.Scaffolding.Shared.Messaging;
using Newtonsoft.Json;
using Xunit;

namespace Microsoft.VisualStudio.Web.CodeGeneration.Tools.Test
{
    public class ScaffoldingServerTests
    {
        [Theory]
        [InlineData(false, 1)]
        [InlineData(true, 0)]
        public void ReadMessages_StopsWhenPeerCloses(bool sendCompletionMessage, int expectedWarnings)
        {
            using var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            var logger = new ShutdownLogger();
            using var server = new ScaffoldingServer(listener, logger);
            using var client = new TcpClient();
            client.Connect(IPAddress.Loopback, server.Port);
            using var socket = listener.AcceptSocket();
            socket.ReceiveTimeout = 5000;
            using var reader = new BinaryReader(new NetworkStream(socket));

            if (sendCompletionMessage)
            {
                var message = server.CreateMessage(MessageTypes.Scaffolding_Completed, null, 1);
                using var writer = new BinaryWriter(client.GetStream(), System.Text.Encoding.UTF8, leaveOpen: true);
                writer.Write(JsonConvert.SerializeObject(message));
            }

            client.Client.Shutdown(SocketShutdown.Send);
            server.ReadMessages(reader);

            Assert.Equal(expectedWarnings, logger.WarningCount);
        }

        private sealed class ShutdownLogger : ILogger
        {
            public int WarningCount { get; private set; }

            public void LogMessage(string message, LogMessageLevel level)
            {
                Assert.Equal(LogMessageLevel.Warning, level);
                Assert.True(++WarningCount == 1, "The read loop logged more than one warning instead of stopping.");
            }

            public void LogMessage(string message) => LogMessage(message, LogMessageLevel.Information);
        }
    }
}
