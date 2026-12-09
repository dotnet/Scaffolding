// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Diagnostics;
using System.IO;
using Microsoft.DotNet.Scaffolding.Shared.ProjectModel;
using Xunit;

namespace Microsoft.VisualStudio.Web.CodeGeneration.Tools.Test
{
    public class WorkerDispatchTests
    {
        private const string WorkerName = "dotnet-aspnet-codegenerator-design.dll";
        private static readonly string BundledWorker = Path.Combine(AppContext.BaseDirectory, "workers", "net8.0", WorkerName);

        [Fact]
        public void MatchingReferenceUsesWorkerBundledWithTool()
        {
            var project = Directory.CreateTempSubdirectory();
            try
            {
                var reference = Path.Combine(project.FullName, WorkerName);
                File.Copy(BundledWorker, reference);

                var worker = Program.ResolveCoreWorker(
                    new[] { new ResolvedReference(WorkerName, reference) }, ".NETCoreApp,Version=v8.0");

                Assert.Equal(BundledWorker, worker);
            }
            finally
            {
                project.Delete(recursive: true);
            }
        }

        [Fact]
        public void MismatchedReferenceReportsBothVersions()
        {
            var reference = typeof(Assert).Assembly.Location;
            var error = Assert.Throws<InvalidOperationException>(() => Program.ResolveCoreWorker(
                new[] { new ResolvedReference(WorkerName, reference) }, ".NETCoreApp,Version=v8.0"));

            Assert.Contains(FileVersionInfo.GetVersionInfo(reference).ProductVersion!.Split('+')[0], error.Message);
            Assert.Contains(FileVersionInfo.GetVersionInfo(BundledWorker).ProductVersion!.Split('+')[0], error.Message);
        }
    }
}
