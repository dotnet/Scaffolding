// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.IO;
using Xunit;

namespace Microsoft.DotNet.Scaffolding.Shared.Tests
{
    [Collection("ConsoleLogger")]
    public class ConsoleLoggerTests
    {
        [Fact]
        public void LogMessage_Warning_WritesToStandardOutput()
        {
            var logger = new ConsoleLogger();
            var originalOutput = Console.Out;
            var originalError = Console.Error;
            using var output = new StringWriter();
            using var error = new StringWriter();

            try
            {
                Console.SetOut(output);
                Console.SetError(error);

                logger.LogMessage("DANGEROUS AND ARMED", LogMessageLevel.Warning);

                Assert.Equal("DANGEROUS AND ARMED" + Environment.NewLine, output.ToString());
                Assert.Empty(error.ToString());
            }
            finally
            {
                Console.SetOut(originalOutput);
                Console.SetError(originalError);
            }
        }
    }

    [CollectionDefinition("ConsoleLogger", DisableParallelization = true)]
    public class ConsoleLoggerCollection
    {
    }
}
