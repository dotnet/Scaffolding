// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Reflection;
using Microsoft.DotNet.Scaffolding.Shared;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.Web.CodeGeneration;
using Moq;
using Xunit;

namespace Microsoft.VisualStudio.Web.CodeGenerators.Mvc
{
    public class CodeGenCommandTests
    {
        private const string ConstructorMessage = "The generator constructor failed.";
        private const string RootCauseMessage = "The generator configuration is invalid.";

        [Fact]
        public void Execute_LogsFullExceptionChainWhenGeneratorCreationFails()
        {
            using var services = new ServiceCollection().BuildServiceProvider();
            var descriptor = new CodeGeneratorDescriptor(typeof(ThrowingGenerator).GetTypeInfo(), services);
            var locator = new Mock<ICodeGeneratorLocator>();
            locator.Setup(x => x.GetCodeGenerator(descriptor.Name)).Returns(descriptor);
            var logger = new Mock<ILogger>();

            var command = new CodeGenCommand(logger.Object, locator.Object);
            command.Execute(new[] { descriptor.Name });

            logger.Verify(x => x.LogMessage(
                It.Is<string>(message => message.Contains(descriptor.Name) && message.Contains(ConstructorMessage)),
                LogMessageLevel.Error), Times.Once);
            logger.Verify(x => x.LogMessage(It.Is<string>(message =>
                message.Contains(ConstructorMessage) &&
                message.Contains(RootCauseMessage) &&
                message.Contains(nameof(ThrowingGenerator) + "..ctor"))), Times.Once);
        }

        private class ThrowingGenerator
        {
            public ThrowingGenerator()
            {
                try
                {
                    throw new FormatException(RootCauseMessage);
                }
                catch (FormatException ex)
                {
                    throw new InvalidOperationException(ConstructorMessage, ex);
                }
            }

            public void GenerateCode(GeneratorModel model)
            {
            }
        }

        private class GeneratorModel
        {
        }
    }
}
