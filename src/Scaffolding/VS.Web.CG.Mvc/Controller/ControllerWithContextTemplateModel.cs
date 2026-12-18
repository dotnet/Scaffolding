// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Collections.Generic;
using Microsoft.DotNet.Scaffolding.Shared;
using Microsoft.DotNet.Scaffolding.Shared.Project;
using Microsoft.VisualStudio.Web.CodeGeneration.EntityFrameworkCore;

namespace Microsoft.VisualStudio.Web.CodeGenerators.Mvc.Controller
{
    public class ControllerWithContextTemplateModel
    {
        public ControllerWithContextTemplateModel(
            ModelType modelType,
            string dbContextFullTypeName)
        {
            if (modelType == null)
            {
                throw new ArgumentNullException(nameof(modelType));
            }

            if (dbContextFullTypeName == null)
            {
                throw new ArgumentNullException(nameof(dbContextFullTypeName));
            }

            ModelType = modelType;

            var classNameModel = new ClassNameModel(dbContextFullTypeName);

            ContextTypeName = classNameModel.ClassName;
            DbContextNamespace = classNameModel.NamespaceName;
        }

        public string ControllerName { get; set; }

        public string AreaName { get; set; }

        public bool UseAsync { get; set; }
        public bool NullableEnabled { get; set; }

        public string ControllerNamespace { get; set; }

        public IModelMetadata ModelMetadata { get; set; }

        public bool IsKeyless => ModelMetadata is ModelMetadata efMetadata && efMetadata.EntityType.FindPrimaryKey() == null;

        public ModelType ModelType { get; private set; }

        public string ControllerRootName => GetControllerRootName(ControllerName);

        internal static string GetControllerRootName(string controllerName)
        {
            return controllerName?.EndsWith(Constants.ControllerSuffix, StringComparison.Ordinal) == true
                ? controllerName.Substring(0, controllerName.Length - Constants.ControllerSuffix.Length)
                : controllerName;
        }

        public string ContextTypeName { get; private set; }

        public string ModelTypeName
        {
            get
            {
                return ModelType.Name;
            }
        }

        public string ModelVariable
        {
            get
            {
                return RoslynUtilities.CreateEscapedIdentifier(ModelTypeName.ToLowerInvariantFirstChar());
            }
        }

        public string EntitySetVariable
        {
            get
            {
                return ContextTypeName.ToLowerInvariantFirstChar();
            }
        }

        public HashSet<string> RequiredNamespaces
        {
            get
            {
                var requiredNamespaces = new SortedSet<string>(StringComparer.Ordinal);
                // We add ControllerNamespace first to make other entries not added to the set if they match.
                requiredNamespaces.Add(ControllerNamespace);

                var modelTypeNamespace = ModelType.Namespace;

                if (!string.IsNullOrWhiteSpace(modelTypeNamespace))
                {
                    requiredNamespaces.Add(modelTypeNamespace);
                }

                if (!string.IsNullOrWhiteSpace(DbContextNamespace))
                {
                    requiredNamespaces.Add(DbContextNamespace);
                }

                // Finally we remove the ControllerNamespace as it's not required.
                requiredNamespaces.Remove(ControllerNamespace);
                return new HashSet<string>(requiredNamespaces);
            }
        }

        public string DbContextNamespace { get; private set; }
    }
}
