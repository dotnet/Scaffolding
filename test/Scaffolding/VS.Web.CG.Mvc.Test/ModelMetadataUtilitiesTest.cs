// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Microsoft.DotNet.Scaffolding.Shared;
using Microsoft.DotNet.Scaffolding.Shared.Project;
using Microsoft.VisualStudio.Web.CodeGeneration.EntityFrameworkCore;
using Microsoft.VisualStudio.Web.CodeGenerators.Mvc.MinimalApi;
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

        [Theory]
        [InlineData("RazorPagesMovie", "RazorPagesMovieContext", "RazorPagesMovie.Data.RazorPagesMovieContext")]
        [InlineData("Custom.Root", "RazorPagesMovieContext", "Custom.Root.Data.RazorPagesMovieContext")]
        [InlineData("Acme.class", "RazorPagesMovieContext", "Acme._class.Data.RazorPagesMovieContext")]
        [InlineData("class.namespace", "RazorPagesMovieContext", "_class._namespace.Data.RazorPagesMovieContext")]
        [InlineData("Acme.record", "RazorPagesMovieContext", "Acme.record.Data.RazorPagesMovieContext")]
        [InlineData("", "RazorPagesMovieContext", "Data.RazorPagesMovieContext")]
        [InlineData("RazorPagesMovie", "CustomNamespace.RazorPagesMovieContext", "CustomNamespace.RazorPagesMovieContext")]
        [InlineData("Acme.class", "CustomNamespace.RazorPagesMovieContext", "CustomNamespace.RazorPagesMovieContext")]
        [InlineData(null, "RazorPagesMovieContext", "RazorPagesMovieContext")]
        public async Task ValidateModelAndGetEFMetadata_ResolvesNewContextName(
            string rootNamespace, string contextName, string expectedFullName)
        {
            var modelType = new ModelType
            {
                Name = "Movie",
                FullName = "Other.Models.Movie",
                Namespace = "Other.Models"
            };
            modelTypesLocator.Setup(m => m.GetType("Movie")).Returns(new[] { modelType });
            modelTypesLocator.Setup(m => m.GetType(contextName)).Returns(Array.Empty<ModelType>());
            var processingResult = new ContextProcessingResult
            {
                ContextProcessingStatus = ContextProcessingStatus.ContextAdded
            };
            efService.Setup(e => e.GetModelMetadata(expectedFullName, modelType, string.Empty, DbProvider.SQLite, false))
                .Returns(Task.FromResult(processingResult));
            var commandLineModel = new TestCommandLineModel
            {
                ModelClass = "Movie",
                DataContextClass = contextName,
                DatabaseProviderString = "sqlite",
                RelativeFolderPath = "Pages/Movies"
            };

            var result = await ModelMetadataUtilities.ValidateModelAndGetEFMetadata(
                commandLineModel, efService.Object, modelTypesLocator.Object, logger.Object,
                string.Empty, rootNamespace);

            Assert.Equal(expectedFullName, result.DbContextFullName);
            Assert.Same(processingResult, result.ContextProcessingResult);
            efService.Verify(e => e.GetModelMetadata(expectedFullName, modelType, string.Empty, DbProvider.SQLite, false), Times.Once);
            efService.VerifyNoOtherCalls();
        }

        [Theory]
        [InlineData("RazorPagesMovieContext", "Existing.Data.RazorPagesMovieContext")]
        [InlineData("Existing.Data.RazorPagesMovieContext", "Existing.Data.RazorPagesMovieContext")]
        [InlineData("RazorPagesMovieContext", "RazorPagesMovieContext")]
        public async Task ValidateModelAndGetEFMetadata_PreservesExistingContextName(
            string contextName, string existingFullName)
        {
            var modelType = new ModelType { Name = "Movie", FullName = "Other.Models.Movie" };
            var contextType = new ModelType { Name = "RazorPagesMovieContext", FullName = existingFullName };
            modelTypesLocator.Setup(m => m.GetType("Movie")).Returns(new[] { modelType });
            modelTypesLocator.Setup(m => m.GetType(contextName)).Returns(new[] { contextType });
            var processingResult = new ContextProcessingResult
            {
                ContextProcessingStatus = ContextProcessingStatus.ContextAvailable
            };
            efService.Setup(e => e.GetModelMetadata(existingFullName, modelType, string.Empty, DbProvider.Existing, false))
                .Returns(Task.FromResult(processingResult));
            var commandLineModel = new TestCommandLineModel
            {
                ModelClass = "Movie",
                DataContextClass = contextName
            };

            var result = await ModelMetadataUtilities.ValidateModelAndGetEFMetadata(
                commandLineModel, efService.Object, modelTypesLocator.Object, logger.Object,
                string.Empty, rootNamespace: "Different.Project");

            Assert.Equal(existingFullName, result.DbContextFullName);
            Assert.Same(processingResult, result.ContextProcessingResult);
            Assert.Equal(DbProvider.Existing, result.DatabaseProvider);
            efService.Verify(e => e.GetModelMetadata(existingFullName, modelType, string.Empty, DbProvider.Existing, false), Times.Once);
            efService.VerifyNoOtherCalls();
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
