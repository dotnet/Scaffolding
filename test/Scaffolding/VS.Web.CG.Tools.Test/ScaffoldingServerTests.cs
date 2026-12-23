// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.DotNet.Scaffolding.Shared;
using Microsoft.DotNet.Scaffolding.Shared.Messaging;
using Xunit;

namespace Microsoft.VisualStudio.Web.CodeGeneration.Tools
{
    public class ScaffoldingServerTests
    {
        [Fact]
        public void WaitForExitStopsListeningWhenChildDoesNotConnect()
        {
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            var logger = new RecordingLogger();
            using var server = new ScaffoldingServer(listener, logger);
            server.Accept();

            server.WaitForExit(TimeSpan.FromSeconds(3));

            Assert.False(listener.Server.IsBound);
            Assert.Empty(logger.Messages);
        }

        [Fact]
        public async Task DisposeStopsListeningWithQueuedConnection()
        {
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            var logger = new RecordingLogger();
            using var server = new ScaffoldingServer(listener, logger);

            using var client = new TcpClient();
            await client.ConnectAsync(IPAddress.Loopback, server.Port);
            Assert.True(listener.Pending());

            server.WaitForExit(TimeSpan.Zero);
            Assert.True(listener.Pending());

            server.Dispose();

            Assert.False(listener.Server.IsBound);
        }

        [Fact]
        public async Task WaitForExitFinishesWhenConnectedChildClosesWithoutCompletionMessage()
        {
            var logger = new RecordingLogger();
            using var server = ScaffoldingServer.Listen(logger);
            var handler = new RecordingHandler();
            server.AddHandler(handler);
            server.Accept();

            using (var client = new TcpClient())
            {
                await client.ConnectAsync(IPAddress.Loopback, server.Port);
                using var writer = new BinaryWriter(client.GetStream());
                writer.Write("{}");
                await handler.MessageReceived.Task.WaitAsync(TimeSpan.FromSeconds(5));
            }

            server.WaitForExit(TimeSpan.FromSeconds(3));

            Assert.Empty(logger.Messages);
        }

        [Fact]
        public async Task WaitForExitDrainsAQueuedConnection()
        {
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            var logger = new RecordingLogger();
            using var server = new ScaffoldingServer(listener, logger);
            var handler = new RecordingHandler();
            server.AddHandler(handler);

            using var client = new TcpClient();
            await client.ConnectAsync(IPAddress.Loopback, server.Port);
            using var writer = new BinaryWriter(client.GetStream(), System.Text.Encoding.UTF8, leaveOpen: true);
            writer.Write("{\"MessageType\":\"test\"}");
            writer.Flush();
            client.Client.Shutdown(SocketShutdown.Send);

            server.Accept();
            server.WaitForExit(TimeSpan.FromSeconds(3));

            Assert.True(handler.MessageReceived.Task.IsCompleted);
            Assert.Empty(logger.Messages);
        }

        [Theory]
        [InlineData(new byte[] { 0x80 }, "Incomplete scaffolding message:")]
        [InlineData(new byte[] { 2, (byte)'{' }, "Incomplete scaffolding message:")]
        [InlineData(new byte[] { 0x80, 0x80, 0x80, 0x80, 0x80 }, "Invalid scaffolding message length:")]
        public async Task InvalidFrameStopsReadingAndLogsWarning(byte[] frame, string warningPrefix)
        {
            var logger = new RecordingLogger();
            using var server = ScaffoldingServer.Listen(logger);
            var handler = new RecordingHandler();
            server.AddHandler(handler);
            server.Accept();

            using var client = new TcpClient();
            await client.ConnectAsync(IPAddress.Loopback, server.Port);
            var stream = client.GetStream();
            await stream.WriteAsync(frame);
            client.Client.Shutdown(SocketShutdown.Send);

            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            Assert.Equal(0, await stream.ReadAsync(new byte[1], timeout.Token));
            server.WaitForExit(TimeSpan.FromSeconds(3));

            var warning = Assert.Single(logger.Messages);
            Assert.Equal(LogMessageLevel.Warning, warning.Level);
            Assert.StartsWith(warningPrefix, warning.Message);
            Assert.False(handler.MessageReceived.Task.IsCompleted);
        }

        [Fact]
        public async Task InvalidFrameWarningReachesConsole()
        {
            var originalError = Console.Error;
            using var error = new StringWriter();
            try
            {
                Console.SetError(error);
                using var server = ScaffoldingServer.Listen(new ConsoleLogger());
                server.Accept();

                using var client = new TcpClient();
                await client.ConnectAsync(IPAddress.Loopback, server.Port);
                var stream = client.GetStream();
                await stream.WriteAsync(new byte[] { 0x80 });
                client.Client.Shutdown(SocketShutdown.Send);

                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                Assert.Equal(0, await stream.ReadAsync(new byte[1], timeout.Token));
                server.WaitForExit(TimeSpan.FromSeconds(3));
            }
            finally
            {
                Console.SetError(originalError);
            }

            Assert.Contains("Incomplete scaffolding message:", error.ToString());
        }

        private sealed class RecordingHandler : IMessageHandler
        {
            public TaskCompletionSource MessageReceived { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

            public bool HandleMessage(IMessageSender sender, Message message)
            {
                MessageReceived.SetResult();
                return true;
            }
        }

        private sealed class RecordingLogger : ILogger
        {
            public ConcurrentQueue<(string Message, LogMessageLevel Level)> Messages { get; } = new();

            public void LogMessage(string message, LogMessageLevel level) => Messages.Enqueue((message, level));

            public void LogMessage(string message) => LogMessage(message, LogMessageLevel.Information);
        }
    }
}
