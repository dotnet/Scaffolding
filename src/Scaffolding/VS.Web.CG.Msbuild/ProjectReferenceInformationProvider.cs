// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.Build.Evaluation;
using Microsoft.DotNet.Scaffolding.Shared.ProjectModel;

namespace Microsoft.VisualStudio.Web.CodeGeneration.Msbuild
{
    public class ProjectReferenceInformationProvider
    {
        public static IEnumerable<ProjectReferenceInformation> GetProjectReferenceInformation(
            string rootProjectPath,
            IEnumerable<string> projectReferences,
            IDictionary<string, string> globalProperties = null,
            string targetFramework = null)
        {
            globalProperties = globalProperties ?? new Dictionary<string, string>();
            var projectReferenceInformation = new List<ProjectReferenceInformation>();
            if (projectReferences == null)
            {
                return projectReferenceInformation;
            }

            var referencePaths = new Queue<string>(
                projectReferences.Select(path => EnsurePathRooted(path, Path.GetDirectoryName(rootProjectPath))));
            var addedProjects = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            addedProjects.Add(rootProjectPath);

            var rootProjDir = Path.GetDirectoryName(rootProjectPath);
            while (referencePaths.Count > 0)
            {
                var currentProjectPath = referencePaths.Dequeue();

                if (addedProjects.Contains(currentProjectPath))
                {
                    //Already added, skip.
                    continue;
                }

                addedProjects.Add(currentProjectPath);
                var currentProject = LoadProject(currentProjectPath, globalProperties, targetFramework);
                if (currentProject == null)
                {
                    continue;
                }

                var referenceInfo = GetProjectInformation(currentProject);
                projectReferenceInformation.Add(referenceInfo);

                var currentProjectReferences = GetProjectReferences(currentProject);
                foreach (var prjRef in currentProjectReferences)
                {
                    referencePaths.Enqueue(prjRef);
                }
            }

            return projectReferenceInformation;
        }

        private static Project LoadProject(
            string projectPath,
            IDictionary<string, string> globalProperties,
            string targetFramework)
        {
            // Returns the already loaded project when one exists with the same global properties.
            var project = ProjectCollection.GlobalProjectCollection.LoadProject(projectPath, globalProperties, toolsVersion: null);
            if (project == null
                || string.IsNullOrEmpty(targetFramework)
                || !string.IsNullOrEmpty(project.GetPropertyValue("TargetFramework")))
            {
                return project;
            }

            // Multi-targeted references are evaluated for the target's framework only when they explicitly target it.
            var targetFrameworks = project.GetPropertyValue("TargetFrameworks")
                .Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(framework => framework.Trim());
            if (!targetFrameworks.Contains(targetFramework, StringComparer.OrdinalIgnoreCase))
            {
                return project;
            }

            var frameworkProperties = new Dictionary<string, string>(globalProperties, StringComparer.OrdinalIgnoreCase)
            {
                ["TargetFramework"] = targetFramework
            };
            return ProjectCollection.GlobalProjectCollection.LoadProject(projectPath, frameworkProperties, toolsVersion: null);
        }

        private static string EnsurePathRooted(string targetPath, string basePath)
        {
            if (string.IsNullOrEmpty(targetPath))
            {
                throw new ArgumentNullException(nameof(targetPath));
            }
            return Path.IsPathRooted(targetPath)
                ? Path.GetFullPath(targetPath)
                : Path.GetFullPath(Path.Combine(basePath, targetPath));
        }

        private static IEnumerable<string> GetProjectReferences(Project project)
        {
            return project.GetItems("ProjectReference")
                .Select(item => item.GetMetadataValue("FullPath"))
                .Where(path => !string.IsNullOrEmpty(path))
                .Select(Path.GetFullPath);
        }

        private static ProjectReferenceInformation GetProjectInformation(Project project)
        {
            var compileItems = project.GetItems("Compile").Select(i => i.EvaluatedInclude);
            var isRazorProject = string.Equals(
                project.GetPropertyValue("UsingMicrosoftNETSdkRazor"),
                "true",
                StringComparison.OrdinalIgnoreCase);
            var razorComponentItems = GetRazorComponentItems(project);
            var fullPath = project.FullPath;
            var name = project.GetProperty("ProjectName")
                ?.EvaluatedValue
                ?? Path.GetFileNameWithoutExtension(fullPath);

            var assemblyPath = project.GetProperty("TargetPath")
                ?.EvaluatedValue;

            var assemblyName = string.IsNullOrEmpty(assemblyPath)
                ? name
                : Path.GetFileNameWithoutExtension(assemblyPath);
            var rootNamespace = project.GetPropertyValue("RootNamespace");

            return new ProjectReferenceInformation()
            {
                ProjectName = name,
                AssemblyName = assemblyName,
                RootNamespace = string.IsNullOrEmpty(rootNamespace) ? name : rootNamespace,
                IsRazorProject = isRazorProject,
                RazorComponentItems = razorComponentItems.ToList(),
                CompilationItems = compileItems.ToList(),
                FullPath = fullPath
            };
        }

        private static IEnumerable<string> GetRazorComponentItems(Project project)
        {
            var razorComponentItems = project.GetItems("RazorComponent")
                .Select(item => item.EvaluatedInclude);
            var defaultRazorComponentItemsEnabled = !string.Equals(
                project.GetPropertyValue("EnableDefaultRazorComponentItems"),
                "false",
                StringComparison.OrdinalIgnoreCase);
            if (!defaultRazorComponentItemsEnabled)
            {
                return razorComponentItems;
            }

            var defaultRazorComponentItems = project.GetItems("Content")
                .Select(item => item.EvaluatedInclude)
                .Where(path => string.Equals(Path.GetExtension(path), ".razor", StringComparison.OrdinalIgnoreCase));
            return razorComponentItems.Concat(defaultRazorComponentItems);
        }
    }
}
