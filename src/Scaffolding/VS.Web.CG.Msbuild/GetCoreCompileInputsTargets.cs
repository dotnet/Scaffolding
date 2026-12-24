// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Build.Evaluation;
using Microsoft.Build.Framework;
using Microsoft.Build.Utilities;

namespace Microsoft.VisualStudio.Web.CodeGeneration.Msbuild
{
    public class GetCoreCompileInputsTargets : Task
    {
        [Required]
        public string ProjectPath { get; set; }

        [Output]
        public ITaskItem[] Targets { get; set; }

        public override bool Execute()
        {
            var globalProperties = ((IBuildEngine6)BuildEngine).GetGlobalProperties();
            using var projects = new ProjectCollection(new Dictionary<string, string>(globalProperties, StringComparer.OrdinalIgnoreCase));
            var project = projects.LoadProject(ProjectPath);
            var instance = project.CreateProjectInstance();
            if (instance.Targets.TryGetValue("CoreCompile", out var coreCompile))
            {
                // Schedule the pre-hooks as dependencies of discovery, not of CoreCompile:
                // MSBuild runs AfterTargets hooks even when the target itself is skipped.
                var preHooks = instance.Targets.Values
                    .Where(target => ExpandTargets(instance, target.BeforeTargets).Contains(coreCompile.Name, StringComparer.OrdinalIgnoreCase))
                    .Select(target => target.Name);
                Targets = ExpandTargets(instance, coreCompile.DependsOnTargets)
                    .Concat(preHooks)
                    .Select(name => new TaskItem(name))
                    .ToArray();
            }

            return true;
        }

        private static string[] ExpandTargets(Microsoft.Build.Execution.ProjectInstance project, string targets) =>
            project.ExpandString(targets).Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }
}
