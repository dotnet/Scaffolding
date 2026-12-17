// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Editing;
using Microsoft.DotNet.Scaffolding.Shared;
using Microsoft.DotNet.Scaffolding.Shared.CodeModifier;
using Microsoft.DotNet.Scaffolding.Shared.CodeModifier.CodeChange;
using Microsoft.DotNet.Scaffolding.Shared.Project;
using Microsoft.DotNet.Scaffolding.Shared.ProjectModel;
using Microsoft.VisualStudio.Web.CodeGeneration;
using Microsoft.VisualStudio.Web.CodeGeneration.CommandLine;
using Microsoft.VisualStudio.Web.CodeGeneration.DotNet;
using Microsoft.VisualStudio.Web.CodeGeneration.EntityFrameworkCore;
using Formatter = Microsoft.CodeAnalysis.Formatting.Formatter;

namespace Microsoft.VisualStudio.Web.CodeGenerators.Mvc.Identity
{
    [Alias("identity")]
    public class IdentityGenerator : ICodeGenerator
    {
        private const string IdentityAreaName = "Identity";
        private const string Main = nameof(Main);
        internal static readonly string DefaultBootstrapVersion = "5";
        // A hashset would allow faster lookups, but would cause a perf hit when formatting the error string for invalid bootstrap version.
        // Also, with a list this small, the lookup perf hit will be largely irrelevant.
        internal static readonly IReadOnlyList<string> ValidBootstrapVersions = new List<string>()
        {
            "4",
            "5"
        };

        internal static readonly string ContentVersionDefault = "Default";
        internal static readonly string ContentVersionBootstrap4 = "Bootstrap4";

        internal static readonly string DefaultContentRelativeBaseDir = "Identity";
        internal static readonly string VersionedContentRelativeBaseDir = "Identity_Versioned";

        //const strings for Program.cs edits.
        internal const string AddDbContext = nameof(AddDbContext);
        internal const string AddDefaultIdentity = nameof(AddDefaultIdentity);
        internal const string AddEntityFrameworkStores = nameof(AddEntityFrameworkStores);
        internal const string OptionsUseConnectionString = "options.{0}(connectionString)";
        internal const string GetConnectionString = nameof(GetConnectionString);
        internal const string UseSqlite = nameof(UseSqlite);
        internal const string UseSqlServer = nameof(UseSqlServer);
        internal const string ProgramCsFileName = "Program.cs";

        private ILogger _logger;
        private IApplicationInfo _applicationInfo;
        private IServiceProvider _serviceProvider;
        private ICodeGeneratorActionsService _codegeneratorActionService;
        private IProjectContext _projectContext;
        private IConnectionStringsWriter _connectionStringsWriter;
        private Workspace _workspace;
        private ICodeGenAssemblyLoadContext _loader;
        private IFileSystem _fileSystem;

        // The default-version content files will go in the default location: "Identity\" - (DefaultContentRelativeBaseDir)
        //      other content versions will go in "Identity_Versioned\[VersionIndicator]\" - (VersionedContentRelativeBaseDir)
        // Doing it this way is to maintain back-compat from before multiple content versions were supported.
        // The default content goes in the place where the only content used to be.
        public IEnumerable<string> TemplateFolders
        {
            get
            {
                return TemplateFoldersUtilities.GetTemplateFolders(
                    Constants.ThisAssemblyName,
                    _applicationInfo.ApplicationBasePath,
                    new[]
                     {
                         Path.Combine(DefaultContentRelativeBaseDir, "Controllers"),
                         Path.Combine(DefaultContentRelativeBaseDir, "Data"),
                         Path.Combine(DefaultContentRelativeBaseDir, "Extensions"),
                         Path.Combine(DefaultContentRelativeBaseDir, "Services"),
                         Path.Combine(DefaultContentRelativeBaseDir, "Pages"),
                         DefaultContentRelativeBaseDir
                     },
                    _projectContext);
            }
        }

        // Returns the set of template folders appropriate for templateModel.ContentVersion
        private IEnumerable<string> GetTemplateFoldersForContentVersion(IdentityGeneratorTemplateModel templateModel)
        {
            if (!(templateModel is IdentityGeneratorTemplateModel2 templateModel2))
            {   // for back-compat
                return TemplateFolders;
            }

            // The default content is packaged under the default location "Identity\*" (no subfolder).
            if (string.Equals(templateModel2.ContentVersion, ContentVersionDefault, StringComparison.Ordinal))
            {
                return TemplateFolders;
            }

            // For non-default bootstrap versions, the content is packaged under "Identity_Versioned\[Version_Identifier]\*"
            // Note: In the future, if content gets pivoted on things other than bootstrap, this logic will need enhancement.
            if (string.Equals(templateModel2.ContentVersion, ContentVersionBootstrap4, StringComparison.Ordinal) ||
                string.Equals(templateModel2.ContentVersion, ContentVersionBootstrap4, StringComparison.Ordinal))
            {
                return TemplateFoldersUtilities.GetTemplateFolders(
                    Constants.ThisAssemblyName,
                    _applicationInfo.ApplicationBasePath,
                    new[] {
                        Path.Combine(VersionedContentRelativeBaseDir, $"Bootstrap{templateModel2.BootstrapVersion}")
                    },
                    _projectContext);
            }

            //return default template path if ContentVersion == DefaultVersion and if we can't figure out/invalid versions of bootstrap.
            //better than throwing an invalid bootstrap version exception.
            return TemplateFolders;
        }

        // Returns the root directory of the template folders appropriate for templateModel.ContentVersion
        private string GetTemplateFolderRootForContentVersion(IdentityGeneratorTemplateModel templateModel)
        {
            string relativePath = null;

            if (templateModel is IdentityGeneratorTemplateModel2 templateModel2)
            {
                if (string.Equals(templateModel2.ContentVersion, ContentVersionDefault, StringComparison.Ordinal))
                {
                    relativePath = DefaultContentRelativeBaseDir;
                }
                else if (string.Equals(templateModel2.ContentVersion, ContentVersionBootstrap4, StringComparison.Ordinal))
                {
                    // Note: In the future, if content gets pivoted on things other than bootstrap, this logic will need enhancement.
                    relativePath = Path.Combine(VersionedContentRelativeBaseDir, $"Bootstrap{templateModel2.BootstrapVersion}");
                }

                if (string.IsNullOrEmpty(relativePath))
                {
                    //set to defaultPath if invalid ContentVersion for Identity scaffolding. Not throwing an InvalidOpException anymore.
                    relativePath = DefaultContentRelativeBaseDir;
                }
            }
            else
            {
                relativePath = DefaultContentRelativeBaseDir;
            }

            return TemplateFoldersUtilities.GetTemplateFolders(
                Constants.ThisAssemblyName,
                _applicationInfo.ApplicationBasePath,
                new[] {
                    relativePath
                },
                _projectContext)
                .First();
        }

        public IdentityGenerator(IApplicationInfo applicationInfo,
            IServiceProvider serviceProvider,
            ICodeGeneratorActionsService actionService,
            IProjectContext projectContext,
            IConnectionStringsWriter connectionStringsWriter,
            Workspace workspace,
            ICodeGenAssemblyLoadContext loader,
            IFileSystem fileSystem,
            ILogger logger)
        {
            _applicationInfo = applicationInfo ?? throw new ArgumentNullException(nameof(applicationInfo));
            _serviceProvider = serviceProvider ?? throw new ArgumentNullException(nameof(serviceProvider));
            _codegeneratorActionService = actionService ?? throw new ArgumentNullException(nameof(actionService));
            _projectContext = projectContext ?? throw new ArgumentNullException(nameof(projectContext));
            _connectionStringsWriter = connectionStringsWriter ?? throw new ArgumentNullException(nameof(connectionStringsWriter));
            _workspace = workspace ?? throw new ArgumentNullException(nameof(workspace));
            _loader = loader ?? throw new ArgumentNullException(nameof(loader));
            _fileSystem = fileSystem ?? throw new ArgumentNullException(nameof(fileSystem));
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        }

        public async Task GenerateCode(IdentityGeneratorCommandLineModel commandlineModel)
        {
            if (commandlineModel == null)
            {
                throw new ArgumentNullException(nameof(commandlineModel));
            }

            if (commandlineModel.ListFiles)
            {
                ShowFileList(commandlineModel.BootstrapVersion);
                return;
            }

            var templateModelBuilder = new IdentityGeneratorTemplateModelBuilder(
                commandlineModel,
                _applicationInfo,
                _projectContext,
                _workspace,
                _loader,
                _fileSystem,
                _logger);

            var templateModel = await templateModelBuilder.ValidateAndBuild();
            EnsureFolderLayout(IdentityAreaName, templateModel);
            //Identity is not supported in minimal apps.
            var modelTypesLocator = new ModelTypesLocator(_workspace);
            var startupType = await ProjectModifierHelper.FindStartupType(modelTypesLocator);
            if (startupType == null)
            {
                //remove IdentityGeneratorFilesConfig.IdentityHostingStartup. This is not super performant but doesn't need to be.
                int hostingStartupIndex = Array.IndexOf(templateModel.FilesToGenerate, IdentityGeneratorFilesConfig.IdentityHostingStartup);
                if (hostingStartupIndex != -1)
                {
                    templateModel.FilesToGenerate = templateModel.FilesToGenerate.Where((source, index) => index != hostingStartupIndex).ToArray();
                }

                //edit Program.cs in minimal hosting scenario
                await EditProgramCsForIdentity(
                    modelTypesLocator,
                    templateModel.DbContextClass,
                    templateModel.UserClass,
                    templateModel.UserClassNamespace,
                    templateModel.DbContextNamespace,
                    templateModel.DatabaseProvider,
                    templateModel.IsUsingExistingDbContext);
            }
            else if (templateModel.IsUsingExistingDbContext &&
                !await EnsureStartupIdentityAsync(_workspace.CurrentSolution, startupType, templateModel, _fileSystem))
            {
                _logger.LogMessage("Startup.ConfigureServices was not modified. Verify that the application registers Identity, its cookie schemes, and its stores for the existing DbContext.", LogMessageLevel.Warning);
            }

            await AddTemplateFiles(templateModel);
            await AddStaticFiles(templateModel);
        }

        internal static async Task<bool> EnsureStartupIdentityAsync(Solution solution, ModelType startupType, IdentityGeneratorTemplateModel templateModel, IFileSystem fileSystem)
        {
            var method = startupType.TypeSymbol.GetMembers("ConfigureServices").OfType<IMethodSymbol>()
                .SingleOrDefault(method => method.DeclaredAccessibility == Accessibility.Public && method.ReturnsVoid &&
                    method.Parameters.Length == 1 &&
                    method.Parameters[0].Type.ToDisplayString() == "Microsoft.Extensions.DependencyInjection.IServiceCollection");
            var declaration = method?.DeclaringSyntaxReferences.SingleOrDefault()?.GetSyntax() as MethodDeclarationSyntax;
            var document = declaration == null ? null : solution.GetDocument(declaration.SyntaxTree);
            if (document?.FilePath == null || (declaration.Body == null && declaration.ExpressionBody == null))
            {
                // Do not edit an inherited method or try to locate where a custom provider is built.
                return false;
            }

            var services = declaration.ParameterList.Parameters[0].Identifier.Text;
            var user = QualifyType(templateModel.UserClassNamespace, templateModel.UserClass);
            var context = QualifyType(templateModel.DbContextNamespace, templateModel.DbContextClass);
            var registration = SyntaxFactory.ParseStatement(ExistingContextIdentityRegistration(services, user, context));

            var body = declaration.Body ?? SyntaxFactory.Block(SyntaxFactory.ExpressionStatement(declaration.ExpressionBody.Expression));
            if (body.Statements.Any(statement => statement.IsEquivalentTo(registration)))
            {
                return true;
            }

            var updated = declaration.WithBody(body.AddStatements(registration.WithAdditionalAnnotations(Formatter.Annotation)))
                .WithExpressionBody(null).WithSemicolonToken(default);
            var root = (CompilationUnitSyntax)await document.GetSyntaxRootAsync();
            root = root.ReplaceNode(declaration, updated);
            const string dependencyInjection = "Microsoft.Extensions.DependencyInjection";
            if (!root.Usings.Any(usingDirective => usingDirective.Alias == null &&
                usingDirective.StaticKeyword.IsKind(SyntaxKind.None) && usingDirective.Name.ToString() == dependencyInjection))
            {
                root = root.AddUsings(SyntaxFactory.UsingDirective(SyntaxFactory.ParseName(dependencyInjection))
                    .WithAdditionalAnnotations(Formatter.Annotation));
            }

            var formatted = await Formatter.FormatAsync(document.WithSyntaxRoot(root), Formatter.Annotation);
            fileSystem.WriteAllText(document.FilePath, (await formatted.GetTextAsync()).ToString());
            return true;
        }

        private static string QualifyType(string ns, string name) =>
            string.IsNullOrEmpty(ns) ? $"global::{name}" : $"global::{ns}.{name}";

        private static string ExistingContextIdentityRegistration(string services, string user, string context)
        {
            const string extensions = "global::Microsoft.Extensions.DependencyInjection";
            const string identity = "global::Microsoft.AspNetCore.Identity";
            const string authenticationOptions = "global::Microsoft.AspNetCore.Authentication.AuthenticationOptions";
            const string options = "global::Microsoft.Extensions.Options";

            return $$"""
                {
                    var scaffoldedIdentity = new {{identity}}.IdentityBuilder(typeof({{user}}), {{services}});
                    var hasSignInManager = global::System.Linq.Enumerable.Any({{services}}, service =>
                        !service.IsKeyedService && service.ServiceType == typeof({{identity}}.SignInManager<{{user}}>));
                    // Preserve existing authentication configuration. The app owns the Identity cookie schemes in this case.
                    if (!global::System.Linq.Enumerable.Any({{services}}, service =>
                        !service.IsKeyedService &&
                        (service.ServiceType == typeof({{options}}.IConfigureOptions<{{authenticationOptions}}>) ||
                         service.ServiceType == typeof({{options}}.IPostConfigureOptions<{{authenticationOptions}}>))))
                    {
                        var authentication = {{services}}.AddAuthentication(options =>
                        {
                            options.DefaultScheme = {{identity}}.IdentityConstants.ApplicationScheme;
                            options.DefaultSignInScheme = {{identity}}.IdentityConstants.ExternalScheme;
                        });
                        {{identity}}.IdentityCookieAuthenticationBuilderExtensions.AddIdentityCookies(authentication);

                        if (!hasSignInManager)
                        {
                            {{services}}.Configure<{{identity}}.IdentityOptions>(options =>
                            {
                                options.Stores.MaxLengthForKeys = 128;
                                options.SignIn.RequireConfirmedAccount = true;
                            });
                        }
                    }

                    if (!hasSignInManager)
                    {
                        scaffoldedIdentity = {{services}}.AddIdentityCore<{{user}}>();
                        {{identity}}.IdentityBuilderExtensions.AddSignInManager(scaffoldedIdentity);
                    }

                    // Detect the UI conventions, not the email sender, to avoid adding the UI twice.
                    if (!global::System.Linq.Enumerable.Any({{services}}, service =>
                        !service.IsKeyedService &&
                        service.ServiceType == typeof({{options}}.IPostConfigureOptions<global::Microsoft.AspNetCore.Mvc.RazorPages.RazorPagesOptions>) &&
                        service.ImplementationType?.GenericTypeArguments.Length == 1 &&
                        service.ImplementationType.GenericTypeArguments[0] == typeof({{user}}) &&
                        service.ImplementationType?.Assembly == typeof({{identity}}.IdentityBuilderUIExtensions).Assembly))
                    {
                        {{identity}}.IdentityBuilderUIExtensions.AddDefaultUI(scaffoldedIdentity);
                    }

                    {{services}}.AddDataProtection();
                    void AddMissingTokenProvider<TProvider>(string name) where TProvider : class, {{identity}}.IUserTwoFactorTokenProvider<{{user}}>
                    {
                        {{extensions}}.Extensions.ServiceCollectionDescriptorExtensions.TryAddTransient<TProvider>({{services}});
                        {{services}}.Configure<{{identity}}.IdentityOptions>(options =>
                        {
                            if (!options.Tokens.ProviderMap.ContainsKey(name))
                            {
                                options.Tokens.ProviderMap.Add(name, new {{identity}}.TokenProviderDescriptor(typeof(TProvider)));
                            }
                        });
                    }

                    AddMissingTokenProvider<{{identity}}.DataProtectorTokenProvider<{{user}}>>({{identity}}.TokenOptions.DefaultProvider);
                    AddMissingTokenProvider<{{identity}}.EmailTokenProvider<{{user}}>>({{identity}}.TokenOptions.DefaultEmailProvider);
                    AddMissingTokenProvider<{{identity}}.PhoneNumberTokenProvider<{{user}}>>({{identity}}.TokenOptions.DefaultPhoneProvider);
                    AddMissingTokenProvider<{{identity}}.AuthenticatorTokenProvider<{{user}}>>({{identity}}.TokenOptions.DefaultAuthenticatorProvider);

                    // The role-aware claims factory associates the role with this user, not another Identity registration.
                    var claimsFactory = global::System.Linq.Enumerable.LastOrDefault({{services}}, service =>
                        !service.IsKeyedService && service.ServiceType == typeof({{identity}}.IUserClaimsPrincipalFactory<{{user}}>))?.ImplementationType;
                    for (; claimsFactory != null; claimsFactory = claimsFactory.BaseType)
                    {
                        if (claimsFactory.IsGenericType &&
                            claimsFactory.GetGenericTypeDefinition() == typeof({{identity}}.UserClaimsPrincipalFactory<,>))
                        {
                            scaffoldedIdentity = new {{identity}}.IdentityBuilder(typeof({{user}}), claimsFactory.GenericTypeArguments[1], {{services}});
                            break;
                        }
                    }

                    if (!global::System.Linq.Enumerable.Any({{services}}, service => service.ServiceType == typeof({{identity}}.IUserStore<{{user}}>)) ||
                        (scaffoldedIdentity.RoleType != null && !global::System.Linq.Enumerable.Any({{services}}, service =>
                            service.ServiceType == typeof({{identity}}.IRoleStore<>).MakeGenericType(scaffoldedIdentity.RoleType))))
                    {
                        {{extensions}}.IdentityEntityFrameworkBuilderExtensions.AddEntityFrameworkStores<{{context}}>(scaffoldedIdentity);
                    }
                }
                """;
        }

        /// <summary>
        /// Edit the Program.cs file for Individual Auth. Adds GlobalStatements found in 'identityMinimalHostingChanges.json' file.
        /// </summary>
        /// <param name="modelTypesLocator">To find Program.cs model type and document for editing</param>
        /// <param name="dbContextClassName">For injecting the DbContext class in statements.</param>
        /// <param name="identityUserClassName">For injecting the IdentityUser class in statements.</param>
        /// <param name="identityUserNamespace">Namespace used to qualify the Identity user type.</param>
        /// <param name="dbContextNamespace">For injecting the namespace for DbContext class in statements.</param>
        /// <param name="databaseProvider">"Database type to use : DbProvider.SqlServer or DbProvider.SQLite"</param>
        /// <param name="isUsingExistingDbContext">Whether database registration is already the application's responsibility.</param>
        /// <returns></returns>
        internal static async Task EditProgramCsForIdentity(
            IModelTypesLocator modelTypesLocator,
            string dbContextClassName,
            string identityUserClassName,
            string identityUserNamespace,
            string dbContextNamespace,
            DbProvider databaseProvider,
            bool isUsingExistingDbContext)
        {
            var assembly = Assembly.GetExecutingAssembly();
            var resourceName = "identityMinimalHostingChanges.json";
            string jsonText = ProjectModelHelper.GetManifestResource(assembly, resourceName);
            CodeModifierConfig identityProgramFileConfig = JsonSerializer.Deserialize<CodeModifierConfig>(jsonText);
            if (identityProgramFileConfig != null)
            {
                var programCsFile = identityProgramFileConfig.Files.FirstOrDefault();
                //Add the newly generated DbContext's namespace.
                programCsFile.Usings = programCsFile.Usings.Append(dbContextNamespace).ToArray();
                if (isUsingExistingDbContext)
                {
                    programCsFile.Usings = programCsFile.Usings.Append("Microsoft.Extensions.DependencyInjection").ToArray();
                }
                var programType = modelTypesLocator.GetType("<Program>$").FirstOrDefault() ?? modelTypesLocator.GetType("Program").FirstOrDefault();
                var programDocument = modelTypesLocator.GetAllDocuments().Where(d => d.Name.EndsWith(ProgramCsFileName)).FirstOrDefault();
                var docEditor = await DocumentEditor.CreateAsync(programDocument);

                var docRoot = docEditor.OriginalRoot as CompilationUnitSyntax;
                var docBuilder = new DocumentBuilder(docEditor, programCsFile, new Microsoft.DotNet.MSIdentity.Shared.ConsoleLogger(jsonOutput: false));
                //adding usings
                var modifiedRoot = docBuilder.AddUsings(new CodeChangeOptions());
                var useTopLevelsStatements = await ProjectModifierHelper.IsUsingTopLevelStatements(modelTypesLocator);
                //add code snippets/changes.
                if (programCsFile.Methods != null && programCsFile.Methods.TryGetValue("Global", out var globalChanges))
                {
                    var filteredChanges = ProjectModifierHelper.FilterCodeSnippets(globalChanges.CodeChanges, new CodeChangeOptions());
                    if (isUsingExistingDbContext)
                    {
                        filteredChanges = filteredChanges.Where(change =>
                            !change.Block.Contains(AddDbContext) && !change.Block.Contains(GetConnectionString)).ToArray();
                    }

                    var updatedIdentifer = ProjectModifierHelper.GetBuilderVariableIdentifierTransformation(modifiedRoot.Members);
                    if (updatedIdentifer.HasValue)
                    {
                        var (_, builderIdentifier) = updatedIdentifer.Value;
                        filteredChanges = ProjectModifierHelper.UpdateVariables(filteredChanges, "builder.", $"{builderIdentifier}.");
                    }

                    var identityUserTypeName = string.IsNullOrEmpty(identityUserNamespace)
                        ? identityUserClassName
                        : $"global::{identityUserNamespace}.{identityUserClassName}";
                    var dbContextTypeName = string.IsNullOrEmpty(dbContextNamespace)
                        ? $"global::{dbContextClassName}"
                        : $"global::{dbContextNamespace}.{dbContextClassName}";
                    ApplyIdentityChanges(filteredChanges, dbContextClassName, dbContextTypeName, identityUserTypeName, databaseProvider);
                    if (isUsingExistingDbContext)
                    {
                        var builderIdentifier = updatedIdentifer?.Item2 ?? "builder";
                        foreach (var change in filteredChanges.Where(change => change.Block.Contains(AddDefaultIdentity)))
                        {
                            // An existing context may be registered indirectly, so AddDbContext is not a reliable anchor.
                            change.InsertAfter = null;
                            change.InsertBefore = new[] { $"{builderIdentifier}.Build(" };
                            change.Block = ExistingContextIdentityRegistration($"{builderIdentifier}.Services",
                                QualifyType(identityUserNamespace, identityUserClassName), dbContextTypeName);
                            change.CheckBlock = null;
                        }
                    }

                    if (useTopLevelsStatements)
                    {
                        modifiedRoot = DocumentBuilder.ApplyChangesToMethod(modifiedRoot, filteredChanges) as CompilationUnitSyntax;
                    }
                    else
                    {
                        var mainMethod = DocumentBuilder.GetMethodFromSyntaxRoot(modifiedRoot, Main);
                        if (mainMethod != null)
                        {
                            var updatedMethod = DocumentBuilder.ApplyChangesToMethod(mainMethod.Body, filteredChanges);
                            modifiedRoot = modifiedRoot?.ReplaceNode(mainMethod.Body, updatedMethod);
                        }
                    }
                    //replace root node with all the updates.
                    docEditor.ReplaceNode(docRoot, modifiedRoot);
                }
                else
                {
                    docEditor.ReplaceNode(docRoot, modifiedRoot);
                }
                //replace root node with all the updates.
                //write to Program.cs file
                await docBuilder.WriteToClassFileAsync(programDocument.FilePath);
            }
        }

        private static void ApplyIdentityChanges(CodeSnippet[] filteredChanges, string dbContextClassName, string dbContextTypeName, string identityUserClassName, DbProvider databaseProvider)
        {
            foreach (var codeChange in filteredChanges)
            {
                codeChange.LeadingTrivia = codeChange.LeadingTrivia ?? new Formatting();
                codeChange.Block = EditIdentityStrings(codeChange.Block, dbContextClassName, dbContextTypeName, identityUserClassName, databaseProvider);
            }
        }

        internal static string EditIdentityStrings(string stringToModify, string dbContextClassName, string dbContextTypeName, string identityUserClassName, DbProvider databaseProvider)
        {
            if (string.IsNullOrEmpty(stringToModify))
            {
                return string.Empty;
            }

            string modifiedString = stringToModify;
            if (stringToModify.Contains(AddDbContext))
            {
                modifiedString = modifiedString.Replace("AddDbContext<{0}>", $"{AddDbContext}<{dbContextTypeName}>");
            }
            if (stringToModify.Contains(AddDefaultIdentity))
            {
                modifiedString = modifiedString.Replace("AddDefaultIdentity<{0}>", $"{AddDefaultIdentity}<{identityUserClassName}>");
            }
            if (stringToModify.Contains(AddEntityFrameworkStores))
            {
                modifiedString = modifiedString.Replace("AddEntityFrameworkStores<{0}>", $"{AddEntityFrameworkStores}<{dbContextTypeName}>");
            }
            if (stringToModify.Contains(OptionsUseConnectionString))
            {
                modifiedString = modifiedString.Replace("options.{0}",
                    databaseProvider.Equals(DbProvider.SQLite) ? $"options.{UseSqlite}" : $"options.{UseSqlServer}");
            }
            if (stringToModify.Contains(GetConnectionString))
            {
                modifiedString = modifiedString.Replace("GetConnectionString(\"{0}\")", $"GetConnectionString(\"{dbContextClassName}Connection\")");
                modifiedString = modifiedString.Replace("Connection string '{0}'", $"Connection string '{dbContextClassName}Connection'");
            }

            return modifiedString;
        }

        private void ShowFileList(string commandBootstrapVersion)
        {
            string contentVersion = string.Equals(commandBootstrapVersion, "4", StringComparison.Ordinal)
                ? ContentVersionBootstrap4
                : ContentVersionDefault;

            _logger.LogMessage("File List:");

            IEnumerable<string> files = IdentityGeneratorFilesConfig.GetFilesToList(contentVersion);

            _logger.LogMessage(string.Join(Environment.NewLine, files));

            if (_fileSystem is SimulationModeFileSystem simModefileSystem)
            {
                foreach (string fileName in files)
                {
                    simModefileSystem.AddMetadataMessage(fileName);
                }
            }
        }

        private async Task AddStaticFiles(IdentityGeneratorTemplateModel templateModel)
        {
            string projectDir = Path.GetDirectoryName(_projectContext.ProjectFullPath);
            string templateFolderRoot = GetTemplateFolderRootForContentVersion(templateModel);

            foreach (IdentityGeneratorFile staticFile in templateModel.FilesToGenerate.Where(f => !f.IsTemplate))
            {
                string outputPath = Path.Combine(projectDir, staticFile.OutputPath);
                if (staticFile.ShouldOverWrite != OverWriteCondition.Never || !DoesFileExist(staticFile, projectDir))
                {
                    // We never overwrite some files like _ViewImports.cshtml.
                    _logger.LogMessage($"Adding static file: {staticFile.Name}", LogMessageLevel.Trace);

                    await _codegeneratorActionService.AddFileAsync(
                        outputPath,
                        Path.Combine(templateFolderRoot, staticFile.SourcePath)
                    );
                }
            }
        }

        private async Task AddTemplateFiles(IdentityGeneratorTemplateModel templateModel)
        {
            string projectDir = Path.GetDirectoryName(_projectContext.ProjectFullPath);
            IEnumerable<IdentityGeneratorFile> templates = templateModel.FilesToGenerate.Where(t => t.IsTemplate);
            IEnumerable<string> templateFolders = GetTemplateFoldersForContentVersion(templateModel);
            foreach (IdentityGeneratorFile template in templates)
            {
                string outputPath = Path.Combine(projectDir, template.OutputPath);
                if (template.ShouldOverWrite != OverWriteCondition.Never || !DoesFileExist(template, projectDir))
                {
                    // We never overwrite some files like _ViewImports.cshtml.
                    _logger.LogMessage($"Adding template: {template.Name}", LogMessageLevel.Trace);

                    await _codegeneratorActionService.AddFileFromTemplateAsync(
                        outputPath,
                        template.SourcePath,
                        templateFolders,
                        templateModel);
                }
            }

            if (!templateModel.IsUsingExistingDbContext)
            {
                _connectionStringsWriter.AddConnectionString(
                    connectionStringName: $"{templateModel.DbContextClass}Connection",
                    databaseName: templateModel.ApplicationName,
                    templateModel.DatabaseProvider.Equals(DbProvider.SQLite) ? DbProvider.SQLite : DbProvider.SqlServer);
            }
        }

        // Returns true if the template file exists in it's output path, or in an alt path (if any are specified)
        private bool DoesFileExist(IdentityGeneratorFile template, string projectDir)
        {
            string outputPath = Path.Combine(projectDir, template.OutputPath);
            if (_fileSystem.FileExists(outputPath))
            {
                return true;
            }

            return template.AltPaths.Any(altPath => _fileSystem.FileExists(Path.Combine(projectDir, altPath)));
        }

        /// <summary>
        /// Creates a folder hierarchy:
        ///     ProjectDir
        ///        \ Areas
        ///            \ IdentityAreaName
        ///                \ Data
        ///                \ Pages
        ///                \ Services
        /// </summary>
        private void EnsureFolderLayout(string identityAreaName, IdentityGeneratorTemplateModel templateModel)
        {
            var areaBasePath = Path.Combine(_applicationInfo.ApplicationBasePath, "Areas");
            if (!_fileSystem.DirectoryExists(areaBasePath))
            {
                _fileSystem.CreateDirectory(areaBasePath);
            }

            var areaPath = Path.Combine(areaBasePath, identityAreaName);
            if (!_fileSystem.DirectoryExists(areaPath))
            {
                _fileSystem.CreateDirectory(areaPath);
            }

            var areaFolders = IdentityGeneratorFilesConfig.GetAreaFolders(
                !templateModel.IsUsingExistingDbContext);

            foreach (var areaFolder in areaFolders)
            {
                var path = Path.Combine(areaPath, areaFolder);
                if (!_fileSystem.DirectoryExists(path))
                {
                    _logger.LogMessage($"Adding folder: {path}", LogMessageLevel.Trace);
                    _fileSystem.CreateDirectory(path);
                }
            }
        }
    }
}
