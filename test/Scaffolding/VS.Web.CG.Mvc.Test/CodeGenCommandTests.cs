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

        [Theory]
        [InlineData(typeof(ThrowingGenerator), typeof(ThrowingGenerator))]
        [InlineData(typeof(GeneratorWithThrowingModel), typeof(ThrowingModel))]
        public void Execute_LogsConciseErrorAndTracesFullExceptionChain(Type generator, Type failingType)
        {
            using var services = new ServiceCollection().BuildServiceProvider();
            var descriptor = new CodeGeneratorDescriptor(generator.GetTypeInfo(), services);
            var locator = new Mock<ICodeGeneratorLocator>();
            locator.Setup(x => x.GetCodeGenerator(descriptor.Name)).Returns(descriptor);
            var logger = new Mock<ILogger>();

            var command = new CodeGenCommand(logger.Object, locator.Object);
            command.Execute(new[] { descriptor.Name });

            Assert.Single(logger.Invocations, call =>
                call.Arguments.Count == 2 && Equals(call.Arguments[1], LogMessageLevel.Error));
            var constructorFrame = failingType.Name + "..ctor";
            Assert.DoesNotContain(logger.Invocations, call =>
                (call.Arguments.Count == 1 || !Equals(call.Arguments[1], LogMessageLevel.Trace)) &&
                (((string)call.Arguments[0]).Contains(RootCauseMessage) ||
                 ((string)call.Arguments[0]).Contains(constructorFrame)));
            logger.Verify(x => x.LogMessage(It.Is<string>(message =>
                message.Contains(ConstructorMessage) &&
                message.Contains(RootCauseMessage) &&
                message.Contains(constructorFrame)), LogMessageLevel.Trace), Times.Once);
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

        private class GeneratorWithThrowingModel
        {
            public void GenerateCode(ThrowingModel model)
            {
            }
        }

        private class ThrowingModel
        {
            public ThrowingModel()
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
        }
    }
}
