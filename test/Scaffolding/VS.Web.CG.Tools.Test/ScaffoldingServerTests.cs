// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.IO;
using System.Reflection;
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
