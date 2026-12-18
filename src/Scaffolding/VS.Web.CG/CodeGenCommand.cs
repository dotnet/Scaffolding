// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Microsoft.DotNet.Scaffolding.Shared;
using Microsoft.VisualStudio.Web.CodeGeneration.Core;

namespace Microsoft.VisualStudio.Web.CodeGeneration
{
    public class CodeGenCommand
    {
        private const string codeGenCommandUsagePrefix = "dotnet aspnet-codegenerator --project [projectname]";

        private readonly ILogger _logger;
        private readonly ICodeGeneratorLocator _locator;

        public CodeGenCommand(ILogger logger, ICodeGeneratorLocator locator)
        {
            if (logger == null)
            {
                throw new ArgumentNullException(nameof(logger));
            }
            if (locator == null)
            {
                throw new ArgumentNullException(nameof(locator));
            }
            _locator = locator;
            _logger = logger;
        }

        public int Execute(string[] args)
        {
            if (args == null || args.Length == 0 || IsHelpArgument(args[0]))
            {
                ShowCodeGeneratorList(_locator.CodeGenerators);
                return 0;
            }
            try
            {
                var codeGeneratorName = args[0];
                _logger.LogMessage("Finding the generator '" + codeGeneratorName + "'...");
                var generatorDescriptor = _locator.GetCodeGenerator(codeGeneratorName);

                var actionInvoker = new ActionInvoker(generatorDescriptor.CodeGeneratorAction);

                _logger.LogMessage("Running the generator '" + codeGeneratorName + "'...");
                actionInvoker.Execute(args);
            }
            catch (Exception ex)
            {
                var summaryException = ex;
                while (summaryException is TargetInvocationException && summaryException.InnerException != null)
                {
                    summaryException = summaryException.InnerException;
                }
                _logger.LogMessage(summaryException.Message, LogMessageLevel.Error);
                if (summaryException is CodeGeneratorCreationException)
                {
                    if (_logger is not ConsoleLogger { IsTracing: true })
                    {
                        _logger.LogMessage(MessageStrings.EnableTracingMessage);
                    }
                }
                else
                {
                    _logger.LogMessage(summaryException.StackTrace);
                }
                _logger.LogMessage(ex.ToString(), LogMessageLevel.Trace);
            }
            return 0;
        }

        private static bool IsHelpArgument(string argument)
        {
            if (argument == null)
            {
                throw new ArgumentNullException(nameof(argument));
            }

            return string.Equals("-h", argument, StringComparison.OrdinalIgnoreCase) ||
                string.Equals("-?", argument, StringComparison.OrdinalIgnoreCase) ||
                string.Equals("--help", argument, StringComparison.OrdinalIgnoreCase);
        }

        private void ShowCodeGeneratorList(IEnumerable<CodeGeneratorDescriptor> codeGenerators)
        {
            if (codeGenerators.Any())
            {
                _logger.LogMessage($"Usage: {codeGenCommandUsagePrefix} [code generator name]\n");
                _logger.LogMessage("Code Generators:");

                foreach (var generator in codeGenerators)
                {
                    _logger.LogMessage(generator.Name);
                }

                _logger.LogMessage($"\nTry {codeGenCommandUsagePrefix} [code generator name] -? for help about specific code generator.");
            }
            else
            {
                _logger.LogMessage("There are no code generators installed to run.");
            }
        }
    }
}
