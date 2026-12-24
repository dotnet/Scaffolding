// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.DotNet.Scaffolding.Shared;
using Microsoft.DotNet.Scaffolding.Shared.Project;
using Microsoft.Extensions.CommandLineUtils;
using Microsoft.VisualStudio.Web.CodeGeneration;
using Microsoft.VisualStudio.Web.CodeGeneration.EntityFrameworkCore;
using Microsoft.VisualStudio.Web.CodeGenerators.Mvc.Identity;
using Microsoft.VisualStudio.Web.CodeGenerators.Mvc.Blazor;
using Microsoft.VisualStudio.Web.CodeGenerators.Mvc.MinimalApi;
using Microsoft.VisualStudio.Web.CodeGenerators.Mvc.Razor;
using Moq;
using Xunit;

namespace Microsoft.VisualStudio.Web.CodeGenerators.Mvc.Test
{
    public class ModelMetadataUtilitiesTest
    {
        private Mock<IEntityFrameworkService> efService;
        private Mock<ICodeModelService> codeModelService;
        private CommonCommandLineModel model;
        private Mock<IModelTypesLocator> modelTypesLocator;
        private Mock<IModelTypesLocator> modelTypesLocatorWithoutContext;
        private Mock<ILogger> logger;

        public ModelMetadataUtilitiesTest()
        {
            efService = new Mock<IEntityFrameworkService>();
            modelTypesLocator = new Mock<IModelTypesLocator>();
            modelTypesLocatorWithoutContext = new Mock<IModelTypesLocator>();
            codeModelService = new Mock<ICodeModelService>();
            logger = new Mock<ILogger>();
        }

        [Fact]
        public async Task TestValidateModelAndGetCodeModelMetadata()
        {
            var modelTypes = new List<ModelType>();
            //Arrange
            model = new TestCommandLineModel()
            {
                ModelClass = "InvalidModel"
            };
            modelTypesLocator.Setup(m => m.GetType("InvalidModel")).Returns(() => { return modelTypes; });

            //Act & Assert
            Exception ex = await Assert.ThrowsAsync<ArgumentException>(
                async () => await ModelMetadataUtilities.ValidateModelAndGetCodeModelMetadata(
                    model,
                    codeModelService.Object,
                    modelTypesLocator.Object));
            Assert.Equal("A type with the name InvalidModel does not exist", ex.Message);

            // Arrange
            var modelType = new ModelType()
            {
                Name = "InvalidModel",
                FullName = "InvalidModel",
                Namespace = ""
            };
            modelTypes.Add(modelType);
            var contextProcessingResult = new ContextProcessingResult()
            {
                ContextProcessingStatus = ContextProcessingStatus.ContextAdded,
                ModelMetadata = null
            };

            codeModelService.Setup(e => e.GetModelMetadata(modelType))
                .Returns(Task.FromResult(contextProcessingResult));

            //Act
            var result = await ModelMetadataUtilities.ValidateModelAndGetCodeModelMetadata(
                    model,
                    codeModelService.Object,
                    modelTypesLocator.Object);

            //Assert
            Assert.Equal(contextProcessingResult.ContextProcessingStatus, result.ContextProcessingResult.ContextProcessingStatus);
            Assert.Equal(modelType, result.ModelType);
        }

        [Fact]
        public async Task TestValidateModelAndGetModelMetadata()
        {
            var modelTypes = new List<ModelType>();
            var dataContextTypes = new List<ModelType>();
            //Arrange
            model = new TestCommandLineModel()
            {
                ModelClass = "SampleModel",
                DataContextClass = "SampleDataContext"
            };
            modelTypesLocator.Setup(m => m.GetType("SampleModel")).Returns(() => { return modelTypes; });
            modelTypesLocator.Setup(m => m.GetType("SampleDataContext")).Returns(() => { return dataContextTypes; });

            //Act & Assert
            Exception ex = await Assert.ThrowsAsync<ArgumentException>(
                async () => await ModelMetadataUtilities.ValidateModelAndGetCodeModelMetadata(
                    model,
                    codeModelService.Object,
                    modelTypesLocator.Object));
            Assert.Equal("A type with the name SampleModel does not exist", ex.Message);

            // Arrange
            var modelType = new ModelType()
            {
                Name = "SampleModel",
                FullName = "SampleModel",
                Namespace = ""
            };

            modelTypes.Add(modelType);
            var contextProcessingResult = new ContextProcessingResult()
            {
                ContextProcessingStatus = ContextProcessingStatus.ContextAdded,
                ModelMetadata = null
            };

            efService.Setup(e => e.GetModelMetadata(model.DataContextClass, modelType, string.Empty, DbProvider.SqlServer, false))
                .Returns(Task.FromResult(contextProcessingResult));

            //Act
            var result = await ModelMetadataUtilities.ValidateModelAndGetEFMetadata(
                    model,
                    efService.Object,
                    modelTypesLocator.Object,
                    logger.Object,
                    string.Empty);

            //Assert
            Assert.Equal(contextProcessingResult.ContextProcessingStatus, result.ContextProcessingResult.ContextProcessingStatus);
            Assert.Equal(modelType, result.ModelType);
            Assert.Equal(model.DataContextClass, result.DbContextFullName);

            // Arrange
            var dataContextType = new ModelType()
            {
                Name = "SampleDatContext",
                FullName = "A.B.C.SampleDataContext"
            };
            dataContextTypes.Add(dataContextType);
            efService.Setup(e => e.GetModelMetadata(dataContextType.FullName, modelType, string.Empty, DbProvider.Existing, false))
                .Returns(Task.FromResult(contextProcessingResult));

            //Act
            result = await ModelMetadataUtilities.ValidateModelAndGetEFMetadata(
                    model,
                    efService.Object,
                    modelTypesLocator.Object,
                    logger.Object,
                    string.Empty);

            //Assert
            Assert.Equal(contextProcessingResult.ContextProcessingStatus, result.ContextProcessingResult.ContextProcessingStatus);
            Assert.Equal(modelType, result.ModelType);
            Assert.Equal(dataContextType.FullName, result.DbContextFullName);
        }

        [Fact]
        public void ValidateCommandline_UseSqlite_SetsDatabaseProviderToSqlite()
        {
            model = new TestCommandLineModel { UseSqlite = true };

            model.ValidateCommandline(logger.Object);

            Assert.Equal("sqlite", model.DatabaseProviderString);
            Assert.Equal(DbProvider.SQLite, model.DatabaseProvider);
        }

        [Theory]
        [InlineData(true, "sqlserver")]
        [InlineData(true, "postgres")]
        [InlineData(true, "invalid")]
        [InlineData(true, " ")]
        public void ValidateCommandline_RejectsInvalidProviderOptions(bool useSqlite, string provider)
        {
            var common = new RazorPageGeneratorModel { UseSqlite = useSqlite, DatabaseProviderString = provider };
            var blazor = new BlazorWebCRUDGeneratorCommandLineModel
            {
                ModelClass = "Product",
                UseSqlite = useSqlite,
                DatabaseProviderString = provider
            };

            Assert.Throws<InvalidOperationException>(() => common.ValidateCommandline(logger.Object));
            Assert.Throws<InvalidOperationException>(() => blazor.ValidateCommandline());
        }

        [Theory]
        [InlineData("invalid")]
        [InlineData(" ")]
        public void ValidateCommandline_PreservesProviderOptionsWhenUseSqliteIsFalse(string provider)
        {
            var common = new RazorPageGeneratorModel { UseSqlite = false, DatabaseProviderString = provider };
            var blazor = new BlazorWebCRUDGeneratorCommandLineModel
            {
                ModelClass = "Product",
                UseSqlite = false,
                DatabaseProviderString = provider
            };

            common.ValidateCommandline(logger.Object);
            blazor.ValidateCommandline();

            Assert.Equal(provider, common.DatabaseProviderString);
            Assert.Equal(provider, blazor.DatabaseProviderString);
        }

        [Theory]
        [InlineData(true, null, DbProvider.SQLite)]
        [InlineData(true, "SQLITE", DbProvider.SQLite)]
        [InlineData(false, "postgres", DbProvider.Postgres)]
        public void Clone_PreservesProviderSelection(bool useSqlite, string provider, DbProvider expected)
        {
            var common = new RazorPageGeneratorModel { UseSqlite = useSqlite, DatabaseProviderString = provider };

            var commonClone = common.Clone();
            Assert.Equal(provider, commonClone.DatabaseProviderString);
            commonClone.ValidateCommandline(logger.Object);

            Assert.Equal(expected, commonClone.DatabaseProvider);
        }

        [Fact]
        public void Clone_PreservesConflictingProviderOptions()
        {
            var common = new RazorPageGeneratorModel { UseSqlite = true, DatabaseProviderString = "sqlserver" };

            Assert.Throws<InvalidOperationException>(() => common.Clone().ValidateCommandline(logger.Object));
        }

        [Fact]
        public void RazorPageUseSqLiteAlias_IsAvailable()
        {
            var command = new CommandLineApplication();
            var parameters = typeof(RazorPageGeneratorModel).GetProperties()
                .Where(p => p.CanWrite && (p.PropertyType == typeof(string) || p.PropertyType == typeof(bool)))
                .Select(p => new ParameterDescriptor(p))
                .ToArray();

            foreach (var parameter in parameters)
            {
                parameter.AddCommandLineParameterTo(command);
            }

            Assert.Contains(command.Options, option => string.Equals(option.LongName, "useSqLite", StringComparison.Ordinal));
            command.Execute(new[] { "--useSqLite" });
            var instance = new RazorPageGeneratorModel();
            foreach (var parameter in parameters)
            {
                parameter.Property.SetValue(instance, parameter.Value);
            }

            Assert.True(instance.UseSqlite);
        }

        [Theory]
        [InlineData("--useSqlite")]
        [InlineData("--useSqLite")]
        [InlineData("-sqlite")]
        public void SqliteOptions_AreParsedForSupportedGeneratorModels(string option)
        {
            Assert.True(ParseOptions<RazorPageGeneratorModel>(option).UseSqlite);
            Assert.True(ParseOptions<BlazorWebCRUDGeneratorCommandLineModel>(option).UseSqlite);
            Assert.True(ParseOptions<IdentityGeneratorCommandLineModel>(option).UseSqlite);
            Assert.True(ParseOptions<BlazorIdentityCommandLineModel>(option).UseSqlite);
        }

        [Theory]
        [InlineData("--useSqlite")]
        [InlineData("--useSqLite")]
        [InlineData("-sqlite")]
        public void SqliteOptions_AreRejectedForMinimalApi(string option)
        {
            Assert.Throws<CommandParsingException>(() => ParseOptions<MinimalApiGeneratorCommandLineModel>(option));
        }

        [Theory]
        [InlineData("--useSqlite")]
        [InlineData("--useSqLite")]
        [InlineData("-sqlite")]
        public void RazorPageSqliteOptions_RejectConflictingProviderButAllowSqlite(string option)
        {
            var conflicting = ParseOptions<RazorPageGeneratorModel>(option, "--databaseProvider", "sqlserver");
            var matching = ParseOptions<RazorPageGeneratorModel>(option, "--databaseProvider", "SQLITE");

            var error = Assert.Throws<InvalidOperationException>(() => conflicting.ValidateCommandline(logger.Object));
            Assert.Contains("--databaseProvider", error.Message);
            matching.ValidateCommandline(logger.Object);
            Assert.Equal(DbProvider.SQLite, matching.DatabaseProvider);
        }

        [Theory]
        [InlineData(true, "sqlserver")]
        [InlineData(true, "postgres")]
        [InlineData(true, "invalid")]
        public void IdentityProviderOptions_RejectUnsupportedOrConflictingInputs(bool useSqlite, string provider)
        {
            Assert.Throws<InvalidOperationException>(() =>
                ModelMetadataUtilities.ResolveDatabaseProviderOptions(provider, useSqlite, isIdentity: true));
        }

        [Theory]
        [InlineData("postgres")]
        [InlineData("invalid")]
        public void IdentityProviderOptions_PreserveInputsWhenUseSqliteIsFalse(string provider)
        {
            var resolved = ModelMetadataUtilities.ResolveDatabaseProviderOptions(provider, useSqlite: false, isIdentity: true);

            Assert.Equal(provider, resolved);
        }

        [Theory]
        [InlineData("--useSqlite")]
        [InlineData("--useSqLite")]
        [InlineData("-sqlite")]
        [InlineData("--databaseProvider", "sqlite")]
        public async Task RazorPageSqliteOptions_SelectSqliteForNewContext(string option, string value = null)
        {
            var args = value == null ? new[] { option } : new[] { option, value };
            var page = ParseOptions<RazorPageGeneratorModel>(args);
            page.ModelClass = "Product";
            page.DataContextClass = "ProductContext";
            page.ValidateCommandline(logger.Object);
            var modelType = new ModelType { Name = "Product", FullName = "Product" };
            modelTypesLocator.Setup(m => m.GetType("Product")).Returns(new[] { modelType });
            modelTypesLocator.Setup(m => m.GetType("ProductContext")).Returns(Array.Empty<ModelType>());
            efService.Setup(e => e.GetModelMetadata("ProductContext", modelType, string.Empty, DbProvider.SQLite, false))
                .ReturnsAsync(new ContextProcessingResult { ContextProcessingStatus = ContextProcessingStatus.ContextAdded });

            var result = await ModelMetadataUtilities.ValidateModelAndGetEFMetadata(
                page.Clone(), efService.Object, modelTypesLocator.Object, logger.Object, string.Empty);

            Assert.Equal(DbProvider.SQLite, result.DatabaseProvider);
            Assert.Equal(ContextProcessingStatus.ContextAdded, result.ContextProcessingResult.ContextProcessingStatus);
        }

        private static T ParseOptions<T>(params string[] args) where T : new()
        {
            var command = new CommandLineApplication();
            var parameters = typeof(T).GetProperties()
                .Where(p => p.CanWrite && (p.PropertyType == typeof(string) || p.PropertyType == typeof(bool)))
                .Select(p => new ParameterDescriptor(p))
                .ToArray();
            foreach (var parameter in parameters)
            {
                parameter.AddCommandLineParameterTo(command);
            }

            command.Execute(args);
            var instance = new T();
            foreach (var parameter in parameters)
            {
                parameter.Property.SetValue(instance, parameter.Value);
            }

            return instance;
        }

        [Fact]
        public async Task TestGetModelEFMetadataMinimalAsync()
        {
            var modelTypes = new List<ModelType>();
            var dataContextTypes = new List<ModelType>();
            //Arrange
            MinimalApiGeneratorCommandLineModel minimalApiModelWithContext = new MinimalApiGeneratorCommandLineModel()
            {
                ModelClass = "SampleModel",
                DataContextClass = "SampleDataContext"
            };

            MinimalApiGeneratorCommandLineModel minimalApiModelWithoutContext = new MinimalApiGeneratorCommandLineModel()
            {
                ModelClass = "SampleModel",
                DataContextClass = string.Empty
            };

            modelTypesLocator.Setup(m => m.GetType("SampleModel")).Returns(() => { return modelTypes; });
            modelTypesLocator.Setup(m => m.GetType("SampleDataContext")).Returns(() => { return dataContextTypes; });

            modelTypesLocatorWithoutContext.Setup(m => m.GetType("SampleModel")).Returns(() => { return modelTypes; });

            //Act & Assert
            Exception ex = await Assert.ThrowsAsync<ArgumentException>(
                async () => await ModelMetadataUtilities.GetModelEFMetadataMinimalAsync(
                    minimalApiModelWithContext,
                    efService.Object,
                    modelTypesLocator.Object,
                    logger.Object,
                    areaName: string.Empty));

            Exception exWithoutContext = await Assert.ThrowsAsync<ArgumentException>(
                async () => await ModelMetadataUtilities.GetModelEFMetadataMinimalAsync(
                    minimalApiModelWithoutContext,
                    efService.Object,
                    modelTypesLocatorWithoutContext.Object,
                    logger.Object,
                    areaName: string.Empty));

            Assert.Equal("A type with the name SampleModel does not exist", ex.Message);
            Assert.Equal("A type with the name SampleModel does not exist", exWithoutContext.Message);

            // Arrange
            var modelType = new ModelType()
            {
                Name = "SampleModel",
                FullName = "SampleModel",
                Namespace = ""
            };

            modelTypes.Add(modelType);
            var contextProcessingResult = new ContextProcessingResult()
            {
                ContextProcessingStatus = ContextProcessingStatus.ContextAdded,
                ModelMetadata = null
            };


            var noContext = new ContextProcessingResult()
            {
                ContextProcessingStatus = ContextProcessingStatus.MissingContext,
                ModelMetadata = null
            };

            efService.Setup(e => e.GetModelMetadata(minimalApiModelWithContext.DataContextClass, modelType, string.Empty, DbProvider.SqlServer, false))
                .Returns(Task.FromResult(contextProcessingResult));

            //Act
            var result = await ModelMetadataUtilities.GetModelEFMetadataMinimalAsync(
                    minimalApiModelWithContext,
                    efService.Object,
                    modelTypesLocator.Object,
                    logger.Object,
                    string.Empty);

            var resultWithoutContext = await ModelMetadataUtilities.GetModelEFMetadataMinimalAsync(
                minimalApiModelWithoutContext,
                efService.Object,
                modelTypesLocatorWithoutContext.Object,
                logger.Object,
                string.Empty);

            //Assert scenario with DbContext
            Assert.Equal(contextProcessingResult.ContextProcessingStatus, result.ContextProcessingResult.ContextProcessingStatus);
            Assert.Equal(modelType, result.ModelType);
            Assert.Equal(minimalApiModelWithContext.DataContextClass, result.DbContextFullName);

            //Assert scenario without DbContext
            Assert.Equal(noContext.ContextProcessingStatus, resultWithoutContext.ContextProcessingResult.ContextProcessingStatus);
            Assert.Equal(modelType, resultWithoutContext.ModelType);
            Assert.Equal(minimalApiModelWithoutContext.DataContextClass, string.Empty);

            // Arrange
            var dataContextType = new ModelType()
            {
                Name = "SampleDatContext",
                FullName = "A.B.C.SampleDataContext"
            };
            dataContextTypes.Add(dataContextType);
            efService.Setup(e => e.GetModelMetadata(dataContextType.FullName, modelType, string.Empty, DbProvider.Existing, false))
                .Returns(Task.FromResult(contextProcessingResult));

            //Act
            result = await ModelMetadataUtilities.GetModelEFMetadataMinimalAsync(
                minimalApiModelWithContext,
                efService.Object,
                modelTypesLocator.Object,
                logger.Object,
                string.Empty);

            //Assert
            Assert.Equal(contextProcessingResult.ContextProcessingStatus, result.ContextProcessingResult.ContextProcessingStatus);
            Assert.Equal(modelType, result.ModelType);
            Assert.Equal(dataContextType.FullName, result.DbContextFullName);
        }

        class TestCommandLineModel : CommonCommandLineModel
        {
            public override CommonCommandLineModel Clone()
            {
                return new TestCommandLineModel();
            }
        }
    }
}
