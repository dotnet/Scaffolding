// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Linq;
using Microsoft.VisualStudio.Web.CodeGeneration.EntityFrameworkCore.Test.TestModels;
using Xunit;
//using Xunit.SkippableFact;

namespace Microsoft.VisualStudio.Web.CodeGeneration.EntityFrameworkCore.Test
{
    public class NavigationMetadataTests
    {
        [SkippableFact]
        public void ManyToOneRelation_Metadata_Is_Correct()
        {
            string runSkippableTests = Environment.GetEnvironmentVariable("SCAFFOLDING_RunSkippableTests");
            Skip.If(string.IsNullOrEmpty(runSkippableTests));

            //Arrange
            var productEntity = TestModel.CategoryProductModel.FindEntityType(typeof(Product));
            var modelMetadata = new ModelMetadata(productEntity, typeof(TestDbContext));

            //Act
            var navigationMetadata = Assert.IsType<NavigationMetadata>(
                modelMetadata.Navigations.FirstOrDefault(p => p.AssociationPropertyName == nameof(Product.Category)));

            //Assert
            Assert.NotNull(navigationMetadata);
            Assert.Equal(nameof(Product.Category), navigationMetadata.AssociationPropertyName);
            Assert.Equal(nameof(TestDbContext.Categories), navigationMetadata.EntitySetName);
            Assert.Equal(nameof(Category.CategoryName), navigationMetadata.DisplayPropertyName);
            Assert.Single(navigationMetadata.ForeignKeyPropertyNames);
            Assert.Equal(nameof(Product.CategoryId), navigationMetadata.ForeignKeyPropertyNames[0]);
            Assert.Single(navigationMetadata.PrimaryKeyNames);
            Assert.Equal(nameof(Category.CategoryId), navigationMetadata.PrimaryKeyNames[0]);
            Assert.Equal(typeof(Category).FullName, navigationMetadata.TypeName);
            Assert.Equal(typeof(Category).Name, navigationMetadata.ShortTypeName);
            Assert.False(navigationMetadata.IsCollection);
            Assert.True(navigationMetadata.IsDependentToPrincipal);
        }

        [SkippableFact]
        public void ForeignKeyRelation_Metadata_Is_Correct()
        {
            string runSkippableTests = Environment.GetEnvironmentVariable("SCAFFOLDING_RunSkippableTests");
            Skip.If(string.IsNullOrEmpty(runSkippableTests));

            //Arrange
            var orderEntity = TestModel.CustomerOrderModel.FindEntityType(typeof(Order));
            var modelMetadata = new ModelMetadata(orderEntity, typeof(TestDbContext));

            //Act
            var navigationMetadata = modelMetadata.Navigations.FirstOrDefault(p => p.AssociationPropertyName == nameof(Order.Customer));

            //Assert
            Assert.NotNull(navigationMetadata);
            Assert.Equal(nameof(Order.Customer), navigationMetadata.AssociationPropertyName);
            Assert.Equal(nameof(TestDbContext.Customers), navigationMetadata.EntitySetName);
            Assert.Equal(nameof(Customer.CustomerId), navigationMetadata.DisplayPropertyName); //Todo
            Assert.Single(navigationMetadata.ForeignKeyPropertyNames);
            Assert.Equal(nameof(Order.CustomerId), navigationMetadata.ForeignKeyPropertyNames[0]);
            Assert.Single(navigationMetadata.PrimaryKeyNames);
            Assert.Equal(nameof(Customer.CustomerId), navigationMetadata.PrimaryKeyNames[0]);
            Assert.Equal(typeof(Customer).FullName, navigationMetadata.TypeName);
            Assert.Equal(typeof(Customer).Name, navigationMetadata.ShortTypeName);
        }

        [SkippableFact]
        public void CollectionNavigation_Is_Included_In_Metadata()
        {
            string runSkippableTests = Environment.GetEnvironmentVariable("SCAFFOLDING_RunSkippableTests");
            Skip.If(string.IsNullOrEmpty(runSkippableTests));

            //Arrange
            var categoryEntity = TestModel.CategoryProductModel.FindEntityType(typeof(Category));
            var modelMetadata = new ModelMetadata(categoryEntity, typeof(TestDbContext));

            //Act
            var navigationMetadata = Assert.IsType<NavigationMetadata>(
                modelMetadata.Navigations.FirstOrDefault(p => p.AssociationPropertyName == nameof(Category.Products)));

            //Assert
            Assert.True(navigationMetadata.IsCollection);
            Assert.False(navigationMetadata.IsDependentToPrincipal);
            Assert.Empty(navigationMetadata.ForeignKeyPropertyNames);
            Assert.Equal(new[] { nameof(Product.ProductId) }, navigationMetadata.PrimaryKeyNames);
            Assert.Equal(nameof(Product.ProductId), navigationMetadata.DisplayPropertyName);
        }

        [SkippableFact]
        public void OwnedCollection_WithShadowForeignKey_Is_Included_In_Metadata()
        {
            string runSkippableTests = Environment.GetEnvironmentVariable("SCAFFOLDING_RunSkippableTests");
            Skip.If(string.IsNullOrEmpty(runSkippableTests));

            var ownedPostEntity = TestModel.ToDependentNavigationModel.FindEntityType(typeof(OwnedPost));
            var modelMetadata = new ModelMetadata(ownedPostEntity, typeof(TestDbContext));

            var navigationMetadata = Assert.IsType<NavigationMetadata>(
                modelMetadata.Navigations.FirstOrDefault(p => p.AssociationPropertyName == nameof(OwnedPost.Tags)));

            Assert.True(navigationMetadata.IsCollection);
            Assert.Empty(navigationMetadata.PrimaryKeyNames);
            // The required field-only value must not take precedence over a readable property.
            Assert.Equal(nameof(OwnedTag.Name), navigationMetadata.DisplayPropertyName);
        }

        [SkippableFact]
        public void FieldOnlyAndHiddenNavigations_Are_Not_Scaffolded()
        {
            string runSkippableTests = Environment.GetEnvironmentVariable("SCAFFOLDING_RunSkippableTests");
            Skip.If(string.IsNullOrEmpty(runSkippableTests));

            var postEntity = TestModel.ToDependentNavigationModel.FindEntityType(typeof(OwnedPost));
            var modelMetadata = new ModelMetadata(postEntity, typeof(TestDbContext));

            Assert.NotNull(postEntity.FindNavigation(OwnedPost.FieldTagsName));
            Assert.NotNull(postEntity.FindSkipNavigation(nameof(OwnedPost.HiddenLabels)));
            Assert.DoesNotContain(modelMetadata.Navigations, n => n.AssociationPropertyName == OwnedPost.FieldTagsName);
            Assert.DoesNotContain(modelMetadata.Navigations, n => n.AssociationPropertyName == nameof(OwnedPost.HiddenLabels));
        }

        [SkippableFact]
        public void ManyToManySkipNavigation_Is_Included_In_Metadata()
        {
            string runSkippableTests = Environment.GetEnvironmentVariable("SCAFFOLDING_RunSkippableTests");
            Skip.If(string.IsNullOrEmpty(runSkippableTests));

            var postEntity = TestModel.ToDependentNavigationModel.FindEntityType(typeof(OwnedPost));
            var modelMetadata = new ModelMetadata(postEntity, typeof(TestDbContext));

            var navigationMetadata = Assert.IsType<NavigationMetadata>(
                modelMetadata.Navigations.FirstOrDefault(p => p.AssociationPropertyName == nameof(OwnedPost.Labels)));

            Assert.True(navigationMetadata.IsCollection);
            Assert.False(navigationMetadata.IsDependentToPrincipal);
            Assert.Equal(new[] { nameof(PostLabel.PostLabelId) }, navigationMetadata.PrimaryKeyNames);
            Assert.Equal(nameof(PostLabel.Text), navigationMetadata.DisplayPropertyName);
        }

        [SkippableFact]
        public void PrincipalSideOneToOne_Is_Included_In_Metadata()
        {
            string runSkippableTests = Environment.GetEnvironmentVariable("SCAFFOLDING_RunSkippableTests");
            Skip.If(string.IsNullOrEmpty(runSkippableTests));

            var postEntity = TestModel.ToDependentNavigationModel.FindEntityType(typeof(OwnedPost));
            var modelMetadata = new ModelMetadata(postEntity, typeof(TestDbContext));

            var navigationMetadata = Assert.IsType<NavigationMetadata>(
                modelMetadata.Navigations.FirstOrDefault(p => p.AssociationPropertyName == nameof(OwnedPost.Header)));

            Assert.False(navigationMetadata.IsCollection);
            Assert.False(navigationMetadata.IsDependentToPrincipal);
            Assert.Empty(navigationMetadata.ForeignKeyPropertyNames);
            Assert.Equal(nameof(PostHeader.Title), navigationMetadata.DisplayPropertyName);
        }

        [SkippableFact]
        public void Independent_Association_Excluded_From_Metadata()
        {
            string runSkippableTests = Environment.GetEnvironmentVariable("SCAFFOLDING_RunSkippableTests");
            Skip.If(string.IsNullOrEmpty(runSkippableTests));

            //Arrange
            var customerEntity = TestModel.CustomerOrderModel.FindEntityType(typeof(Customer));
            var modelMetadata = new ModelMetadata(customerEntity, typeof(TestDbContext));

            //Act
            var navigationMetadata = modelMetadata.Navigations.FirstOrDefault(p => p.AssociationPropertyName == nameof(Customer.CustomerDetails));

            //Assert
            Assert.Null(navigationMetadata);
        }
    }
}
