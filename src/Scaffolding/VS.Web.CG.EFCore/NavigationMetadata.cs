// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Diagnostics.Contracts;
using System.Linq;
using System.Reflection;
using Microsoft.EntityFrameworkCore.Metadata;

namespace Microsoft.VisualStudio.Web.CodeGeneration.EntityFrameworkCore
{
    public class NavigationMetadata : INavigationMetadata
    {
        public NavigationMetadata(INavigation navigation, Type dbContextType)
        {
            Contract.Assert(navigation != null);

            AssociationPropertyName = navigation.Name;
            IsCollection = navigation.IsCollection;
            IsDependentToPrincipal = navigation.IsOnDependent;

            IEntityType otherEntityType = navigation.TargetEntityType;
            SetTargetType(otherEntityType, dbContextType);

            if (!navigation.IsOnDependent)
            {
                SetToDependentKeys(otherEntityType);
                return;
            }

            PrimaryKeyNames = navigation.ForeignKey.PrincipalKey.Properties.Select(pk => pk.Name).ToArray();
            ForeignKeyPropertyNames = navigation.ForeignKey.Properties
                .Where(p => p.DeclaringType == navigation.DeclaringType)
                .Select(p => p.Name)
                .ToArray();

            // The default for the display property is the primary key of the navigation.
            DisplayPropertyName = PrimaryKeyNames[0];

            // If there is a non nullable string property in the navigation's target type, we use that instead.
            var displayPropertyCandidate = navigation
                .TargetEntityType
                .GetProperties()
                .FirstOrDefault(p => !p.IsNullable && p.ClrType == typeof(string));

            if (displayPropertyCandidate != null)
            {
                DisplayPropertyName = displayPropertyCandidate.Name;
            }
        }

        internal NavigationMetadata(ISkipNavigation navigation, Type dbContextType)
        {
            Contract.Assert(navigation != null);

            AssociationPropertyName = navigation.Name;
            IsCollection = navigation.IsCollection;

            IEntityType otherEntityType = navigation.TargetEntityType;
            SetTargetType(otherEntityType, dbContextType);
            SetToDependentKeys(otherEntityType);
        }

        private void SetTargetType(IEntityType targetEntityType, Type dbContextType)
        {
            EntitySetName = ModelMetadata.GetEntitySetName(dbContextType, targetEntityType.ClrType);
            TypeName = targetEntityType.ClrType.GetTypeInfo().FullName;
            ShortTypeName = targetEntityType.ClrType.GetTypeInfo().Name;
        }

        // Collections, principal-side references, and skip navigations have no foreign key on the
        // scaffolded entity, so they only expose CLR-visible target properties for display.
        private void SetToDependentKeys(IEntityType targetEntityType)
        {
            ForeignKeyPropertyNames = Array.Empty<string>();
            PrimaryKeyNames = targetEntityType.FindPrimaryKey()?.Properties
                .Where(ModelMetadata.IsScaffoldableProperty)
                .Select(p => p.Name)
                .ToArray() ?? Array.Empty<string>();

            var visibleProperties = targetEntityType.GetProperties().Where(ModelMetadata.IsScaffoldableProperty).ToList();
            DisplayPropertyName = visibleProperties.FirstOrDefault(p => !p.IsNullable && p.ClrType == typeof(string))?.Name
                ?? PrimaryKeyNames.FirstOrDefault()
                ?? visibleProperties.FirstOrDefault()?.Name;
        }

        public string AssociationPropertyName { get; set; }

        public bool IsCollection { get; private set; }

        /// <summary>
        /// True when the scaffolded entity holds the foreign key, so the navigation can be edited with a drop-down list.
        /// </summary>
        public bool IsDependentToPrincipal { get; private set; }

        public string DisplayPropertyName { get; set; }

        public string EntitySetName { get; set; }

        public string[] ForeignKeyPropertyNames { get; set; }

        public string[] PrimaryKeyNames { get; set; }

        public string ShortTypeName { get; set; }

        public string TypeName { get; set; }
    }
}
