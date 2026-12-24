// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.DotNet.Scaffolding.Shared;
using Microsoft.DotNet.Scaffolding.Shared.ProjectModel;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.Web.CodeGeneration;
using Microsoft.VisualStudio.Web.CodeGeneration.DotNet;

namespace Microsoft.VisualStudio.Web.CodeGenerators.Mvc.View
{
    public abstract class ViewScaffolderBase : CommonGeneratorBase
    {
        private protected const string FormFieldsTemplate = "_FormFields.cshtml";
        private const string FormFieldsOptIn = "@* SharedFormFields *@";

        protected readonly IProjectContext _projectContext;
        protected readonly ICodeGeneratorActionsService _codeGeneratorActionsService;
        protected readonly IServiceProvider _serviceProvider;
        protected readonly ILogger _logger;

        public ViewScaffolderBase(
            IProjectContext projectDependencyProvider,
            IApplicationInfo applicationInfo,
            ICodeGeneratorActionsService codeGeneratorActionsService,
            IServiceProvider serviceProvider,
            ILogger logger)
            : base(applicationInfo)
        {
            if (projectDependencyProvider == null)
            {
                throw new ArgumentNullException(nameof(projectDependencyProvider));
            }

            if (applicationInfo == null)
            {
                throw new ArgumentNullException(nameof(applicationInfo));
            }

            if (codeGeneratorActionsService == null)
            {
                throw new ArgumentNullException(nameof(codeGeneratorActionsService));
            }

            if (serviceProvider == null)
            {
                throw new ArgumentNullException(nameof(serviceProvider));
            }

            if (logger == null)
            {
                throw new ArgumentNullException(nameof(logger));
            }

            _projectContext = projectDependencyProvider;
            _codeGeneratorActionsService = codeGeneratorActionsService;
            _serviceProvider = serviceProvider;
            _logger = logger;
        }

        public virtual IEnumerable<string> TemplateFolders
        {
            get
            {
                return TemplateFoldersUtilities.GetTemplateFolders(
                    containingProject: Constants.ThisAssemblyName,
                    applicationBasePath: ApplicationInfo.ApplicationBasePath,
                    baseFolders: new[] { ViewGenerator.DefaultContentRelativeBaseDir },
                    projectContext: _projectContext);
            }
        }

        private static string ContentVersionFromModel(ViewGeneratorModel model)
        {
            if (string.IsNullOrEmpty(model.BootstrapVersion)
                || string.Equals(model.BootstrapVersion, ViewGenerator.DefaultBootstrapVersion, StringComparison.Ordinal))
            {
                return ViewGenerator.ContentVersionDefault;
            }
            else if (string.Equals(model.BootstrapVersion, "4", StringComparison.Ordinal))
            {
                return ViewGenerator.ContentVersionBootstrap4;
            }
            return ViewGenerator.ContentVersionDefault;
        }

        protected IEnumerable<string> GetTemplateFoldersForContentVersion(ViewGeneratorModel model)
        {
            if (string.IsNullOrEmpty(model.BootstrapVersion))
            {   // for back-compat
                return TemplateFolders;
            }

            string contentVersion = ContentVersionFromModel(model);

            // the default content is packaged under the default location (no subfolder)
            if (string.Equals(contentVersion, ViewGenerator.ContentVersionDefault, StringComparison.Ordinal))
            {
                return TemplateFolders;
            }

            if (string.Equals(contentVersion, ViewGenerator.ContentVersionBootstrap4, StringComparison.Ordinal))
            {
                return TemplateFoldersUtilities.GetTemplateFolders(
                    containingProject: Constants.ThisAssemblyName,
                    applicationBasePath: ApplicationInfo.ApplicationBasePath,
                    baseFolders: new[] { Path.Combine(ViewGenerator.VersionedContentRelativeBaseDir, ViewGenerator.ContentVersionBootstrap4) },
                    projectContext: _projectContext);
            }
            else if (string.Equals(contentVersion, ViewGenerator.ContentVersionBootstrap4, StringComparison.Ordinal))
            {
                return TemplateFoldersUtilities.GetTemplateFolders(
                    containingProject: Constants.ThisAssemblyName,
                    applicationBasePath: ApplicationInfo.ApplicationBasePath,
                    baseFolders: new[] { Path.Combine(ViewGenerator.VersionedContentRelativeBaseDir, ViewGenerator.ContentVersionBootstrap4) },
                    projectContext: _projectContext);
            }
            return TemplateFolders;
        }

        protected async Task AddRequiredFiles(ViewGeneratorModel viewGeneratorModel)
        {
            IEnumerable<RequiredFileEntity> requiredFiles = GetRequiredFiles(viewGeneratorModel);
            string templateFolder = GetTemplateFoldersForContentVersion(viewGeneratorModel).First();

            foreach (var file in requiredFiles)
            {
                if (!File.Exists(Path.Combine(ApplicationInfo.ApplicationBasePath, file.OutputPath)))
                {
                    await _codeGeneratorActionsService.AddFileAsync(
                        Path.Combine(ApplicationInfo.ApplicationBasePath, file.OutputPath),
                        Path.Combine(templateFolder, file.TemplateName));
                    _logger.LogMessage($"Added additional file :{file.OutputPath}");
                }
            }
        }

        public abstract Task GenerateCode(ViewGeneratorModel viewGeneratorModel);

        internal async Task GenerateView(ViewGeneratorModel viewGeneratorModel, ModelTypeAndContextModel modelTypeAndContextModel, string outputPath)
        {
            IEnumerable<string> templateFolders = GetTemplateFoldersForContentVersion(viewGeneratorModel);

            if (viewGeneratorModel.ViewName.EndsWith(Constants.ViewExtension, StringComparison.OrdinalIgnoreCase))
            {
                int viewNameLength = viewGeneratorModel.ViewName.Length - Constants.ViewExtension.Length;
                viewGeneratorModel.ViewName = viewGeneratorModel.ViewName.Substring(0, viewNameLength);
            }

            var templateModel = GetViewGeneratorTemplateModel(viewGeneratorModel, modelTypeAndContextModel);
            await AddViewFromTemplate(outputPath, viewGeneratorModel.TemplateName, templateFolders, templateModel);
            _logger.LogMessage("Added View : " + outputPath.Substring(ApplicationInfo.ApplicationBasePath.Length));

            await AddRequiredFiles(viewGeneratorModel);
        }

        private protected static bool IsFormTemplate(string templateName) =>
            string.Equals(templateName, ViewTemplate.CreateViewTemplate.Name, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(templateName, ViewTemplate.EditViewTemplate.Name, StringComparison.OrdinalIgnoreCase);

        private protected bool SupportsFormFields(string templateName, IEnumerable<string> templateFolders)
        {
            if (!IsFormTemplate(templateName))
            {
                return false;
            }

            var path = ResolveViewTemplate(templateName + Constants.RazorTemplateExtension, templateFolders);
            var fileSystem = _serviceProvider.GetService<IFileSystem>();
            var content = fileSystem != null ? fileSystem.ReadAllText(path) : File.ReadAllText(path);
            return content.StartsWith(FormFieldsOptIn, StringComparison.Ordinal);
        }

        private protected string ResolveViewTemplate(string templateFileName, IEnumerable<string> templateFolders)
        {
            var locator = _serviceProvider.GetService<IFilesLocator>() ?? new FilesLocator();
            return locator.GetFilePath(templateFileName, templateFolders);
        }

        private protected async Task AddViewFromTemplate(string outputPath, string templateName, IEnumerable<string> templateFolders, ViewGeneratorTemplateModel templateModel)
        {
            if (!templateModel.UseSharedFormFields && SupportsFormFields(templateName, templateFolders))
            {
                templateModel.IsEditForm = string.Equals(templateName, ViewTemplate.EditViewTemplate.Name, StringComparison.OrdinalIgnoreCase);
                templateModel.FormFields = await _codeGeneratorActionsService.ExecuteTemplate(FormFieldsTemplate, templateFolders, templateModel);
            }

            await _codeGeneratorActionsService.AddFileFromTemplateAsync(
                outputPath, templateName + Constants.RazorTemplateExtension, templateFolders, templateModel);
        }

        protected abstract IEnumerable<RequiredFileEntity> GetRequiredFiles(ViewGeneratorModel viewGeneratorModel);

        protected ViewGeneratorTemplateModel GetViewGeneratorTemplateModel(ViewGeneratorModel viewGeneratorModel, ModelTypeAndContextModel modelTypeAndContextModel)
        {
            bool isLayoutSelected = !viewGeneratorModel.PartialView &&
                (viewGeneratorModel.UseDefaultLayout || !String.IsNullOrEmpty(viewGeneratorModel.LayoutPage));

            ViewGeneratorTemplateModel templateModel = new ViewGeneratorTemplateModel()
            {
                ViewDataTypeName = modelTypeAndContextModel?.ModelType?.FullName,
                ViewDataTypeShortName = modelTypeAndContextModel?.ModelType?.Name,
                ViewName = viewGeneratorModel.ViewName,
                LayoutPageFile = viewGeneratorModel.LayoutPage,
                IsLayoutPageSelected = isLayoutSelected,
                IsPartialView = viewGeneratorModel.PartialView,
                ReferenceScriptLibraries = viewGeneratorModel.ReferenceScriptLibraries,
                ModelMetadata = modelTypeAndContextModel?.ContextProcessingResult?.ModelMetadata,
                JQueryVersion = "1.10.2", //Todo,
                NullableEnabled = _projectContext.Nullable,
                BootstrapVersion = viewGeneratorModel.BootstrapVersion
            };

            return templateModel;
        }
    }
}
