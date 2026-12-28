// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.DotNet.Scaffolding.Shared;
using Microsoft.DotNet.Scaffolding.Shared.Messaging;
using Moq;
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
            var logger = new Mock<ILogger>(MockBehavior.Strict);
            var warnings = 0;
            logger.Setup(l => l.LogMessage(It.IsAny<string>(), LogMessageLevel.Warning))
                .Callback(() => Assert.True(++warnings == 1, "The read loop retried after the peer closed."));
            using var server = new ScaffoldingServer(listener, logger.Object);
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

            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
            typeof(ScaffoldingServer).GetField("_reader", flags).SetValue(server, reader);
            typeof(ScaffoldingServer).GetMethod("ReadMessages", flags).Invoke(server, null);

            logger.Verify(l => l.LogMessage(It.IsAny<string>(), LogMessageLevel.Warning),
                Times.Exactly(expectedWarnings));
            logger.VerifyNoOtherCalls();
        }

        [Fact]
        public async Task WaitForExit_PendingAccept_UsesFullTimeout()
        {
            var logger = new Mock<ILogger>();
            using var server = ScaffoldingServer.Listen(logger.Object);
            using var client = new TcpClient();
            server.Accept();
            try
            {
                var elapsed = Stopwatch.StartNew();

                server.WaitForExit(TimeSpan.FromSeconds(1));

                Assert.True(elapsed.Elapsed >= TimeSpan.FromMilliseconds(900),
                    "WaitForExit did not wait for the full timeout while acceptance was pending.");
            }
            finally
            {
                await client.ConnectAsync(IPAddress.Loopback, server.Port);
                using var writer = new BinaryWriter(client.GetStream(), System.Text.Encoding.UTF8, leaveOpen: true);
                writer.Write(JsonConvert.SerializeObject(new Message
                {
                    MessageType = MessageTypes.Scaffolding_Completed.Value
                }));
                writer.Flush();
                server.WaitForExit(TimeSpan.FromSeconds(3));
            }
            logger.VerifyNoOtherCalls();
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task WaitForExit_ClientDisconnect_WaitsForReadLoop(bool terminationRequested)
        {
            var logger = new Mock<ILogger>();
            using var server = ScaffoldingServer.Listen(logger.Object);
            using var client = new TcpClient();
            using var releaseHandler = new ManualResetEventSlim();
            var handlerEntered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var waitStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var handler = new Mock<IMessageHandler>();
            handler.Setup(h => h.HandleMessage(It.IsAny<IMessageSender>(), It.IsAny<Message>()))
                .Returns((IMessageSender sender, Message message) =>
                {
                    if (terminationRequested)
                    {
                        sender.Send(sender.CreateMessage(MessageTypes.Terminate, null, 1));
                    }
                    handlerEntered.SetResult(true);
                    if (!releaseHandler.Wait(TimeSpan.FromSeconds(10)))
                    {
                        throw new TimeoutException("Test did not release the message handler.");
                    }
                    return true;
                });
            server.AddHandler(handler.Object);
            server.Accept();
            Task wait = Task.CompletedTask;
            try
            {
                await client.ConnectAsync(IPAddress.Loopback, server.Port);
                using var writer = new BinaryWriter(client.GetStream(), System.Text.Encoding.UTF8, leaveOpen: true);
                writer.Write(JsonConvert.SerializeObject(new Message { MessageType = "test" }));
                writer.Flush();
                await handlerEntered.Task.WaitAsync(TimeSpan.FromSeconds(10));

                wait = Task.Run(() =>
                {
                    waitStarted.SetResult(true);
                    server.WaitForExit(TimeSpan.FromSeconds(3));
                });
                await waitStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));
                await Task.WhenAny(wait, Task.Delay(200));
                Assert.False(wait.IsCompleted, "WaitForExit returned while the read loop was still processing.");

                releaseHandler.Set();
                client.Client.Shutdown(SocketShutdown.Send);
                await wait.WaitAsync(TimeSpan.FromSeconds(10));

                logger.Verify(l => l.LogMessage(It.IsAny<string>(), LogMessageLevel.Warning),
                    terminationRequested ? Times.Never() : Times.Once());
                logger.VerifyNoOtherCalls();
            }
            finally
            {
                releaseHandler.Set();
                client.Close();
                await wait.WaitAsync(TimeSpan.FromSeconds(10));
            }
        }

        [Theory]
        [InlineData("EOF", false)]
        [InlineData("IO", false)]
        [InlineData("Disposed", false)]
        [InlineData("EOF", true)]
        [InlineData("IO", true)]
        [InlineData("Disposed", true)]
        public void ReadMessages_Disconnect_StopsReadingAndWarnsOnlyIfUnexpected(
            string failure, bool terminationRequested)
        {
            Exception exception = failure switch
            {
                "EOF" => new EndOfStreamException(),
                "IO" => new IOException("Connection lost."),
                "Disposed" => new ObjectDisposedException("stream"),
                _ => throw new ArgumentOutOfRangeException(nameof(failure))
            };
            var logger = new Mock<ILogger>();
            using var input = new MemoryStream();
            using var output = new MemoryStream();
            using var writer = new BinaryWriter(output);
            var reader = new Mock<BinaryReader>(input);
            using var binaryReader = reader.Object;
            reader.SetupSequence(r => r.ReadString())
                .Throws(exception)
                .Returns(JsonConvert.SerializeObject(new Message
                {
                    MessageType = MessageTypes.Scaffolding_Completed.Value
                }));
            using var server = ScaffoldingServer.Listen(logger.Object);

            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
            // Exercise the private read loop synchronously without racing Accept's async thread.
            typeof(ScaffoldingServer).GetField("_reader", flags).SetValue(server, binaryReader);
            typeof(ScaffoldingServer).GetField("_writer", flags).SetValue(server, writer);
            if (terminationRequested)
            {
                Assert.True(server.Send(server.CreateMessage(MessageTypes.Terminate, null, 1)));
                Assert.True(server.TerminateSessionRequested);
            }

            typeof(ScaffoldingServer).GetMethod("ReadMessages", flags).Invoke(server, null);

            reader.Verify(r => r.ReadString(), Times.Once);
            logger.Verify(l => l.LogMessage(exception.Message, LogMessageLevel.Warning),
                terminationRequested ? Times.Never() : Times.Once());
            logger.VerifyNoOtherCalls();
        }
    }
}
