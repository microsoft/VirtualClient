// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

namespace VirtualClient
{
    using System;
    using System.Collections.Generic;
    using System.Collections.ObjectModel;
    using System.Data;
    using System.Diagnostics;
    using System.IO;
    using System.IO.Abstractions;
    using System.Linq;
    using System.Reflection;
    using System.Runtime.InteropServices;
    using System.Security.Cryptography.X509Certificates;
    using System.Text.RegularExpressions;
    using System.Threading;
    using System.Threading.Tasks;
    using Microsoft.Extensions.Configuration;
    using Microsoft.Extensions.DependencyInjection;
    using Microsoft.Extensions.Logging;
    using Microsoft.Extensions.Logging.Abstractions;
    using VirtualClient.Cleanup;
    using VirtualClient.Common;
    using VirtualClient.Common.Extensions;
    using VirtualClient.Common.Telemetry;
    using VirtualClient.Configuration;
    using VirtualClient.Contracts;
    using VirtualClient.Contracts.Metadata;
    using VirtualClient.Contracts.Proxy;
    using VirtualClient.Identity;
    using VirtualClient.Logging;
    using VirtualClient.Proxy;

    /// <summary>
    /// Base class for Virtual Client commands.
    /// </summary>
    public abstract class CommandBase
    {
        private IDictionary<string, IConvertible> pathReplacements;

        /// <summary>
        /// Initializes a new instance of the <see cref="CommandBase"/> class.
        /// </summary>
        protected CommandBase()
        {
            this.CertificateManager = new CertificateManager();
            this.ClientId = Environment.MachineName;
            this.ClientInstance = Guid.NewGuid();
            this.ExperimentId = Guid.NewGuid().ToString().ToLowerInvariant();
        }

        /// <summary>
        /// The port(s) to use to listen to HTTP traffic for the Virtual Client REST API.
        /// </summary>
        public IDictionary<string, int> ApiPorts { get; set; }

        /// <summary>
        /// Used to create workaround for scenarios where we want to use an option as either
        /// a flag or as one with a value (e.g. --archive-logs --archive-logs=/home/user/archive/logs).
        /// </summary>
        public IList<string> ArchiveLogTargets { get; set; }

        /// <summary>
        /// A path to archive any existing log files before execution. Default = the user profile/home directory.
        /// </summary>
        public string ArchiveLogsPath
        {
            get
            {
                string archivePath = null;
                if (this.ArchiveLogTargets != null)
                {
                    if (this.ArchiveLogTargets.Count == 0)
                    {
                        archivePath = "{Default}";
                    }
                    else
                    {
                        archivePath = this.ArchiveLogTargets.FirstOrDefault();
                    }
                }

                return archivePath;
            }
        }

        /// <summary>
        /// A set of target resources to clean (e.g. logs, packages, state, all).
        /// </summary>
        public IList<string> CleanTargets { get; set; }

        /// <summary>
        /// The ID to use as the identifier for the agent (i.e. the instance of Virtual Client)
        /// and to include in telemetry output.
        /// </summary>
        public string ClientId { get; set; }

        /// <summary>
        /// The ID to use as the identifier for the agent (i.e. the instance of Virtual Client)
        /// and to include in telemetry output.
        /// </summary>
        public Guid ClientInstance { get; }

        /// <summary>
        /// Describes the target store/endpoint to which content files/logs should be uploaded.
        /// </summary>
        public string ContentStore { get; set; }

        /// <summary>
        /// Parameter defines the content path format/structure using a template to use when uploading content
        /// to target storage resources. When not defined the 'Default' structure is used.
        /// </summary>
        public string ContentPathTemplate { get; set; }

        /// <summary>
        /// Describes the target Event Hub namespace to which telemetry should be sent.
        /// </summary>
        public string EventHubStore { get; set; }

        /// <summary>
        /// Describes the target Event Hub namespace to which telemetry should be sent.
        /// </summary>
        public IEnumerable<string> Loggers { get; set; }

        /// <summary>
        /// The execution system/environment platform (e.g. Azure).
        /// </summary>
        public string ExecutionSystem { get; set; }

        /// <summary>
        /// Defines the time at which the application will wait for the application to wait for processes
        /// to exit or for telemetry to be flushed before exiting regardless.
        /// </summary>
        public TimeSpan ExitWait { get; set; }

        /// <summary>
        /// Defines an explicit time for which the application will wait before exiting. This is correlated with
        /// the exit/flush wait supplied by the user on the command line.
        /// </summary>
        public DateTime ExitWaitTimeout { get; set; }

        /// <summary>
        /// The ID to use for the experiment and to include in telemetry output.
        /// </summary>
        public string ExperimentId { get; set; }

        /// <summary>
        /// True if a request to archive existing log files is provided.
        /// </summary>
        public bool IsArchiveLogsRequested
        {
            get
            {
                return !string.IsNullOrWhiteSpace(this.ArchiveLogsPath);
            }
        }

        /// <summary>
        /// True if a request to perform clean operations was requested on the
        /// command line.
        /// </summary>
        public bool IsCleanRequested
        {
            get
            {
                return this.CleanTargets != null || this.LogRetention != null;
            }
        }

        /// <summary>
        /// A set of target resources to keep isolated (e.g. logs, packages, state, all).
        /// </summary>
        public IList<string> IsolationTargets { get; set; }

        /// <summary>
        /// Describes the target Key Vault store where secrets and certificates should be accessed.
        /// </summary>
        public string KeyVaultStore { get; set; }

        /// <summary>
        /// An alternate directory to which write log files. Setting this overrides
        /// the defaults and takes precedence over any 'VC_LOGS_DIR' environment variable values.
        /// </summary>
        /// <remarks>
        /// Order of Priority
        /// 1) --log-dir command line option defined location
        /// 2) VC_LOGS_DIR environment variable defined location
        /// 3) default /logs folder location.
        /// </remarks>
        public string LogDirectory { get; set; }

        /// <summary>
        /// The logging level for the application (0 = Trace, 1 = Debug, 2 = Information, 3 = Warning, 4 = Error, 5 = Critical).
        /// </summary>
        public LogLevel? LoggingLevel { get; set; }

        /// <summary>
        /// The retention period to keep log files. If not defined, log files will be left on
        /// the system indefinitely.
        /// </summary>
        public TimeSpan? LogRetention { get; set; }

        /// <summary>
        /// True if the output of processes executed should be logged to files in
        /// the logs directory.
        /// </summary>
        public bool LogToFile { get; set; }

        /// <summary>
        /// Metadata properties (key/value pairs) supplied to the application.
        /// </summary>
        public IDictionary<string, IConvertible> Metadata { get; set; }

        /// <summary>
        /// Additional or override parameters (key/value pairs) supplied to the application.
        /// </summary>
        public IDictionary<string, IConvertible> Parameters { get; set; }

        /// <summary>
        /// An alternate directory to which packages should be downloaded. Setting this overrides
        /// the defaults and takes precedence over any 'VC_PACKAGES_DIR' environment variable values.
        /// </summary>
        /// <remarks>
        /// Order of Priority:
        /// 1) --package-dir command line option defined location
        /// 2) VC_PACKAGES_DIR environment variable defined location
        /// 3) default /packages folder location.
        /// </remarks>
        public string PackageDirectory { get; set; }

        /// <summary>
        /// Describes the target store/endpoint from which dependency packages should be downloaded.
        /// </summary>
        public string PackageStore { get; set; }

        /// <summary>
        /// The workload/monitoring profiles to execute (e.g. PERF-CPU-OPENSSL.json).
        /// </summary>
        public IEnumerable<DependencyProfileReference> Profiles { get; set; }

        /// <summary>
        /// Blob store that is behind (backed by) a proxy API service endpoint. Blobs are uploaded
        /// or downloaded from the proxy endpoint.
        /// </summary>
        public Uri ProxyApiUri { get; set; }

        /// <summary>
        /// An alternate directory to which state files/documents should be written. Setting this overrides
        /// the defaults and takes precedence over any 'VC_STATE_DIR' environment variable values.
        /// </summary>
        /// <remarks>
        /// Order of Priority
        /// 1) --state-dir command line option defined location
        /// 2) VC_STATE_DIR environment variable defined location
        /// 3) default /state folder location.
        /// </remarks>
        public string StateDirectory { get; set; }

        /// <summary>
        /// The target agents/systems to establish an SSH session (e.g. anyuser@192.168.1.15;pass_w_@rd).
        /// </summary>
        public IEnumerable<string> Targets { get; set; }

        /// <summary>
        /// An alternate directory to which temp files/documents should be written. Setting this overrides
        /// the defaults and takes precedence over any 'VC_TEMP_DIR' environment variable values.
        /// </summary>
        /// <remarks>
        /// Order of Priority
        /// 1) --temp-dir command line option defined location
        /// 2) VC_TEMP_DIR environment variable defined location
        /// 3) default /temp folder location.
        /// </remarks>
        public string TempDirectory { get; set; }

        /// <summary>s
        /// True to have debug/verbose output emitted to standard output on
        /// the console/terminal.
        /// </summary>
        public bool Verbose { get; set; }

        /// <summary>
        /// Certificate manager overwritable for unit testing.
        /// </summary>
        protected ICertificateManager CertificateManager { get; set; }

        /// <summary>
        /// Issues a request to the OS to reboot.
        /// </summary>
        /// <param name="dependencies">Provides required dependencies for requesting a reboot.</param>
        public static Task RebootSystemAsync(IServiceCollection dependencies)
        {
            ISystemManagement systemManagement = dependencies.GetService<ISystemManagement>();
            return systemManagement.RebootSystemAsync(CancellationToken.None);
        }

        /// <summary>
        /// Executes the default workload execution command.
        /// </summary>
        /// <param name="args">The arguments provided to the application on the command line.</param>
        /// <param name="cancellationTokenSource">Provides a token that can be used to cancel the command operations.</param>
        /// <returns>The exit code for the command operations.</returns>
        public async Task<int> ExecuteAsync(string[] args, CancellationTokenSource cancellationTokenSource)
        {
            int exitCode = 0;
            ILogger logger = null;

            try
            {
                CancellationToken cancellationToken = cancellationTokenSource.Token;
                PlatformID osPlatform = Environment.OSVersion.Platform;
                Architecture cpuArchitecture = RuntimeInformation.ProcessArchitecture;

                PlatformSpecifics.ThrowIfNotSupported(osPlatform);
                PlatformSpecifics.ThrowIfNotSupported(cpuArchitecture);
                PlatformSpecifics platformSpecifics = new PlatformSpecifics(osPlatform, cpuArchitecture);

                if (this.LoggingLevel == null)
                {
                    // Default log level is Debug/Verbose to ensure standard output + error
                    // for processes executed is output to console/screen.
                    this.LoggingLevel = LogLevel.Debug;
                }

                // Ensure a valid experiment ID and client ID are defined if not
                // provided on the command line.
                if (string.IsNullOrWhiteSpace(this.ClientId))
                {
                    this.ClientId = Environment.MachineName;
                }

                if (string.IsNullOrWhiteSpace(this.ExperimentId))
                {
                    this.ExperimentId = Guid.NewGuid().ToString().ToLowerInvariant();
                }

                if (string.IsNullOrWhiteSpace(this.PackageStore))
                {
                    this.PackageStore = EndpointUtility.DefaultPackageStoreUri;
                }

                this.Initialize(args, platformSpecifics);
                this.SetGlobalTelemetryProperties(args);

                // Users can override the location of the "logs", "packages", "state" and "temp" folders on the command line
                // or by using environment variables. This is used in scenarios where VC may be used as a base for other
                // applications that want to have a shared resource + dependency directories.
                this.EvaluateDirectoryPathOverrides(platformSpecifics);

                // Security:
                // For security reasons, certain directories cannot be outside of the Virtual Client application root directory.
                // This prevents malicious users from overwriting unintended directories/files on the system.
                this.ValidatePathContainment(platformSpecifics);
                this.SetEnvironmentVariables(platformSpecifics);

                ComponentTypeCache.Instance.LoadComponentTypes(AppDomain.CurrentDomain.BaseDirectory);

                // Setup any dependencies required by the application.
                IServiceCollection dependencies = this.InitializeDependencies(args, platformSpecifics);
                logger = dependencies.GetService<ILogger>();

                if (this.IsArchiveLogsRequested)
                {
                    await this.ArchiveLogsAsync(dependencies, cancellationToken, logger);
                }

                if (this.IsCleanRequested)
                {
                    await this.CleanAsync(dependencies, cancellationToken, logger);
                }

                exitCode = await this.ExecuteAsync(args, dependencies, cancellationTokenSource);
            }
            catch (OperationCanceledException)
            {
                // Expected when the Ctrl-C is pressed to cancel operation.
            }
            catch (NotSupportedException exc)
            {
                Program.LogErrorMessage(logger, exc, EventContext.Persisted());
                exitCode = (int)ErrorReason.NotSupported;
            }
            catch (StartupException exc)
            {
                // The type of exceptions are captured upstream by the profile
                // execution components.
                Program.LogErrorMessage(logger, exc, EventContext.Persisted());
                exitCode = (int)exc.Reason;
            }
            catch (VirtualClientException exc)
            {
                // The type of exceptions are captured upstream by the profile
                // execution components.
                exitCode = (int)exc.Reason;
            }
            catch (Exception exc)
            {
                Program.LogErrorMessage(logger, exc, EventContext.Persisted());
                exitCode = 1;
            }

            return exitCode;
        }

        /// <summary>
        /// Executes the default workload execution command.
        /// </summary>
        /// <param name="args">The arguments provided to the application on the command line.</param>
        /// <param name="dependencies">Dependencies/services created for the application.</param>
        /// <param name="cancellationTokenSource">Provides a token that can be used to cancel the command operations.</param>
        /// <returns>The exit code for the command operations.</returns>
        protected abstract Task<int> ExecuteAsync(string[] args, IServiceCollection dependencies, CancellationTokenSource cancellationTokenSource);

        /// <summary>
        /// Archives any existing log files in the logs directory.
        /// </summary>
        /// <param name="dependencies">Provides system management functions required to execute the clean operations.</param>
        /// <param name="cancellationToken">A token that can be used to cancel the operations.</param>
        /// <param name="logger"></param>
        protected async Task ArchiveLogsAsync(IServiceCollection dependencies, CancellationToken cancellationToken, ILogger logger = null)
        {
            EventContext telemetryContext = EventContext.Persisted();
            ISystemManagement systemManagement = dependencies.GetService<ISystemManagement>();
            PlatformSpecifics platformSpecifics = systemManagement.PlatformSpecifics;

            string archiveDirectory = this.ArchiveLogsPath;

            if (archiveDirectory == "{Default}")
            {
                string rootDirectory = null;
                if (systemManagement.Platform == PlatformID.Unix)
                {
                    rootDirectory = platformSpecifics.GetEnvironmentVariable(EnvironmentVariable.HOME);
                }
                else
                {
                    rootDirectory = platformSpecifics.GetEnvironmentVariable(EnvironmentVariable.USERPROFILE);
                }

                archiveDirectory = platformSpecifics.Combine(rootDirectory, "archive", "logs");
            }

            telemetryContext.AddContext("archivePath", archiveDirectory);

            // The logging has to come at the end in case any of the loggers write
            // log files to the /logs directory. These might get deleted by the clean
            // operations. Having the logging last helps ensure we do not miss those logs.
            (logger ?? NullLogger.Instance).LogMessage($"ArchiveLogs", LogLevel.Information, telemetryContext);


            await systemManagement.ArchiveLogsDirectoryAsync(archiveDirectory, cancellationToken);
        }

        /// <summary>
        /// Executes clean/reset operations within the Virtual Client application folder. This is used to 
        /// cleanup resources such as the "logs", "packages" and "state" directories.
        /// </summary>
        /// <param name="dependencies">Provides system management functions required to execute the clean operations.</param>
        /// <param name="cancellationToken">A token that can be used to cancel the operations.</param>
        /// <param name="logger"></param>
        protected async Task CleanAsync(IServiceCollection dependencies, CancellationToken cancellationToken, ILogger logger = null)
        {
            VirtualClient.Contracts.ResourceTargets targets = null;
            DateTime? logRetentionDate = null;
            EventContext telemetryContext = EventContext.Persisted();

            try
            {
                ISystemManagement systemManagement = dependencies.GetService<ISystemManagement>();

                if (this.LogRetention != null)
                {
                    logRetentionDate = DateTime.UtcNow.Subtract(this.LogRetention.Value);
                }

                if (this.CleanTargets != null)
                {
                    if (this.CleanTargets?.Any() != true)
                    {
                        // --clean used as a flag
                        targets = VirtualClient.Contracts.ResourceTargets.Create();
                    }
                    else
                    {
                        targets = VirtualClient.Contracts.ResourceTargets.Create(this.CleanTargets);
                    }

                    telemetryContext.AddContext("cleanTargets", this.CleanTargets);

                    if (this.LogRetention != null)
                    {
                        telemetryContext.AddContext("logRetention", this.LogRetention);
                    }

                    if (targets.TargetLogs)
                    {
                        try
                        {
                            await systemManagement.CleanLogsDirectoryAsync(cancellationToken, logRetentionDate);
                            await systemManagement.CleanContentUploadsDirectoryAsync(cancellationToken, logRetentionDate);
                        }
                        catch
                        {
                            // Best effort.
                        }
                    }

                    if (targets.TargetPackages)
                    {
                        await systemManagement.CleanPackagesDirectoryAsync(cancellationToken);
                    }

                    if (targets.TargetState)
                    {
                        await systemManagement.CleanStateDirectoryAsync(cancellationToken);
                    }

                    if (targets.TargetTemp)
                    {
                        await systemManagement.CleanTempDirectoryAsync(cancellationToken);
                    }
                }
                else if (logRetentionDate != null)
                {
                    telemetryContext.AddContext("logRetention", this.LogRetention);

                    try
                    {
                        await systemManagement.CleanLogsDirectoryAsync(cancellationToken, logRetentionDate);
                    }
                    catch
                    {
                        // Best effort.
                    }
                }
            }
            finally
            {
                // The logging has to come at the end in case any of the loggers write
                // log files to the /logs directory. These might get deleted by the clean
                // operations. Having the logging last helps ensure we do not miss those logs.
                (logger ?? NullLogger.Instance).LogMessage($"CleanLogs", LogLevel.Information, telemetryContext);
            }
        }

        /// <summary>
        /// Checks to see if the user has overridden the default directory path locations
        /// (e.g. logs, packages, state) on the command line or via environment variables
        /// and sets the application to use them if so.
        /// </summary>
        /// <param name="platformSpecifics">Defines the fundamental directory paths for the application.</param>
        protected void EvaluateDirectoryPathOverrides(PlatformSpecifics platformSpecifics)
        {
            ResourceTargets isolationTargets = ResourceTargets.None;
            if (this.IsolationTargets != null)
            {
                if (this.IsolationTargets?.Any() != true)
                {
                    // --isolated used as a flag
                    isolationTargets = ResourceTargets.Create();
                }
                else
                {
                    isolationTargets = ResourceTargets.Create(this.IsolationTargets);
                }
            }

            // Logs Directory
            // -------------------------------------------------
            // Priority (logs directory):
            // 1) --log-dir command line option
            // 2) VC_LOGS_DIR environment variable
            // 3) Default location
            string logDirectory = platformSpecifics.LogsDirectory;
            if (!string.IsNullOrWhiteSpace(this.LogDirectory))
            {
                // Users can override on the command line with the --log-dir option.
                logDirectory = this.LogDirectory;
            }
            else
            {
                // Users can also override using the 'VC_LOGS_DIR' environment variable.
                string environmentVariableValue = platformSpecifics.GetEnvironmentVariable(EnvironmentVariable.VC_LOGS_DIR);
                if (!string.IsNullOrWhiteSpace(environmentVariableValue))
                {
                    logDirectory = environmentVariableValue;
                }
            }

            // Fully qualify the log directory.
            if (!Path.IsPathRooted(logDirectory))
            {
                logDirectory = Path.GetFullPath(logDirectory);
            }

            if (isolationTargets.TargetLogs && !logDirectory.EndsWith(this.ExperimentId, StringComparison.OrdinalIgnoreCase))
            {
                logDirectory = platformSpecifics.Combine(logDirectory, this.ExperimentId);
            }

            platformSpecifics.LogsDirectory = this.EvaluatePathReplacements(logDirectory, platformSpecifics);


            // Packages Directory
            // -------------------------------------------------
            // Priority (packages directory):
            // 1) --package-dir command line option
            // 2) VC_PACKAGES_DIR environment variable
            // 3) Default location
            string packageDirectory = platformSpecifics.PackagesDirectory;
            if (!string.IsNullOrWhiteSpace(this.PackageDirectory))
            {
                // Users can override on the command line with the --package-dir option.
                packageDirectory = this.PackageDirectory;
            }
            else
            {
                // Users can also override using the 'VC_PACKAGES_DIR' environment variable.
                string environmentVariableValue = platformSpecifics.GetEnvironmentVariable(EnvironmentVariable.VC_PACKAGES_DIR);
                if (!string.IsNullOrWhiteSpace(environmentVariableValue))
                {
                    packageDirectory = environmentVariableValue;
                }
            }

            // Fully qualify the package directory.
            if (!Path.IsPathRooted(packageDirectory))
            {
                packageDirectory = Path.GetFullPath(packageDirectory);
            }

            if (isolationTargets.TargetPackages && !packageDirectory.EndsWith(this.ExperimentId, StringComparison.OrdinalIgnoreCase))
            {
                packageDirectory = platformSpecifics.Combine(packageDirectory, this.ExperimentId);
            }

            platformSpecifics.PackagesDirectory = this.EvaluatePathReplacements(packageDirectory, platformSpecifics);

            // State Directory
            // -------------------------------------------------
            // Priority (state directory):
            // 1) --state-dir command line option
            // 2) VC_STATE_DIR environment variable
            // 3) Default location
            string stateDirectory = platformSpecifics.StateDirectory;
            if (!string.IsNullOrWhiteSpace(this.StateDirectory))
            {
                // Users can override on the command line with the --state-dir option.
                stateDirectory = this.StateDirectory;
            }
            else
            {
                // Users can also override using the 'VC_STATE_DIR' environment variable.
                string environmentVariableValue = platformSpecifics.GetEnvironmentVariable(EnvironmentVariable.VC_STATE_DIR);
                if (!string.IsNullOrWhiteSpace(environmentVariableValue))
                {
                    stateDirectory = environmentVariableValue;
                }
            }

            // Fully qualify the state directory.
            if (!Path.IsPathRooted(stateDirectory))
            {
                stateDirectory = OptionFactory.ToFullPath(stateDirectory);
            }

            if (isolationTargets.TargetState && !stateDirectory.EndsWith(this.ExperimentId, StringComparison.OrdinalIgnoreCase))
            {
                stateDirectory = platformSpecifics.Combine(stateDirectory, this.ExperimentId);
            }

            platformSpecifics.StateDirectory = this.EvaluatePathReplacements(stateDirectory, platformSpecifics);

            // Temp Directory
            // -------------------------------------------------
            // Priority (temp directory):
            // 1) --temp-dir command line option
            // 2) VC_TEMP_DIR environment variable
            // 3) Default location
            string tempDirectory = platformSpecifics.TempDirectory;
            if (!string.IsNullOrWhiteSpace(this.TempDirectory))
            {
                // Users can override on the command line with the --temp-dir option.
                tempDirectory = this.TempDirectory;
            }
            else
            {
                // Users can also override using the 'VC_TEMP_DIR' environment variable.
                string environmentVariableValue = platformSpecifics.GetEnvironmentVariable(EnvironmentVariable.VC_TEMP_DIR);
                if (!string.IsNullOrWhiteSpace(environmentVariableValue))
                {
                    tempDirectory = environmentVariableValue;
                }
            }

            // Fully qualify the temp directory.
            if (!Path.IsPathRooted(tempDirectory))
            {
                tempDirectory = Path.GetFullPath(tempDirectory);
            }

            if (isolationTargets.TargetTemp && !tempDirectory.EndsWith(this.ExperimentId, StringComparison.OrdinalIgnoreCase))
            {
                tempDirectory = platformSpecifics.Combine(tempDirectory, this.ExperimentId);
            }

            platformSpecifics.TempDirectory = this.EvaluatePathReplacements(tempDirectory, platformSpecifics);
        }

        /// <summary>
        /// Returns the full set of logger definitions to use when constructing the application
        /// logging facilities.
        /// </summary>
        protected virtual IEnumerable<string> GetLoggerDefinitions()
        {
            List<string> loggerDefinitions = this.Loggers?.Select(logger => logger.Trim())?.Distinct()?.ToList() ?? new List<string>();

            // Add default console logging
            // e.g. (--logger=console)
            if (loggerDefinitions?.Any(l => Regex.IsMatch(l, "^console$", RegexOptions.IgnoreCase)) != true)
            {
                loggerDefinitions.Add("console");
            }

            // backward compatibility for --eventhub
            if (!string.IsNullOrEmpty(this.EventHubStore) && loggerDefinitions?.Any(l => Regex.IsMatch(l, "^eventhub", RegexOptions.IgnoreCase)) != true)
            {
                loggerDefinitions.Add($"eventhub;{this.EventHubStore}");
            }

            // Proxy API client
            // e.g. (--logger=proxy -> --logger=proxy;http://192.168.1.25:9812)
            if (this.ProxyApiUri != null && loggerDefinitions?.Any(l => Regex.IsMatch(l, "^proxy;http", RegexOptions.IgnoreCase)) != true)
            {
                // Remove if --logger=proxy was supplied. We need a complete definition.
                loggerDefinitions.Remove("proxy");
                loggerDefinitions.Add($"proxy;{this.ProxyApiUri.ToString()}");
            }

            return loggerDefinitions;
        }

        /// <summary>
        /// Returns assembly version information for the application.
        /// </summary>
        /// <param name="platformVersion">The version of the open source platform core..</param>
        /// <param name="extensionsVersion">The version of any extensions to the platform.</param>
        protected void GetVersionInfo(out string platformVersion, out string extensionsVersion)
        {
            platformVersion = FileVersionInfo.GetVersionInfo(Assembly.GetExecutingAssembly().Location).FileVersion;
            extensionsVersion = null;

            // If a VC extension dll exist, then the appVersion in telemetry will be replaced by the extension version.
            string[] versionDllFiles = Directory.GetFiles(Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location), "*VirtualClient.Version.dll");
            if (versionDllFiles.Length > 0)
            {
                extensionsVersion = versionDllFiles.ToList().Select(f => FileVersionInfo.GetVersionInfo(f).FileVersion).FirstOrDefault();
            }
        }

        /// <summary>
        /// Initializes the command runtime before dependency initialization and execution.
        /// </summary>
        protected virtual void Initialize(string[] args, PlatformSpecifics platformSpecifics)
        {
            // Allows derived command classes to modify any of the existing
            // properties before setting global telemetry, initializing dependencies,
            // and execution.
        }

        /// <summary>
        /// Initializes dependencies required by Virtual Client application operations.
        /// </summary>
        protected virtual IServiceCollection InitializeDependencies(string[] args, PlatformSpecifics platformSpecifics)
        {
            if (this.Metadata?.Any() == true)
            {
                // Metadata passed into VC on the command line.
                VirtualClientRuntime.CommandLineMetadata = new ReadOnlyDictionary<string, IConvertible>(this.Metadata);
            }

            if (this.Parameters?.Any() == true)
            {
                // Parameters passed into VC on the command line.
                VirtualClientRuntime.CommandLineParameters = new ReadOnlyDictionary<string, IConvertible>(this.Parameters);
            }

            if (this.Verbose)
            {
                this.LoggingLevel = LogLevel.Trace;
            }
            else if (this.LoggingLevel == null)
            {
                this.LoggingLevel = LogLevel.Information;
            }

            IConfiguration configuration = Program.LoadAppSettings();
            IConvertible telemetrySource = null;
            this.Parameters?.TryGetValue(GlobalParameter.TelemetrySource, out telemetrySource);

            ISystemManagement systemManagement = DependencyFactory.CreateSystemManager(this.ClientId, this.ExperimentId, platformSpecifics, this.ExecutionSystem);
            IApiManager apiManager = new ApiManager(systemManagement.FirewallManager);
            IAuthorizationManager authorizationManager = new AuthorizationManager();
            ICertificateManager certificateManager = new CertificateManager();
            IProfileManager profileManager = new ProfileManager();
            ISshClientFactory sshClientFactory = new SshClientFactory();
            ApiClientManager apiClientManager = new ApiClientManager(this.ApiPorts);

            // Ensure the core/fundamental directories exist.
            this.CreateCoreDirectories(platformSpecifics, systemManagement.FileSystem);

            IServiceCollection dependencies = new ServiceCollection();
            dependencies.AddSingleton<PlatformSpecifics>(platformSpecifics);
            dependencies.AddSingleton<IApiManager>(apiManager);
            dependencies.AddSingleton<IApiClientManager>(apiClientManager);
            dependencies.AddSingleton<IAuthorizationManager>(authorizationManager);
            dependencies.AddSingleton<ICertificateManager>(certificateManager);
            dependencies.AddSingleton<IConfiguration>(configuration);
            dependencies.AddSingleton<IDiskManager>(systemManagement.DiskManager);
            dependencies.AddSingleton<IExpressionEvaluator>(ProfileExpressionEvaluator.Instance);
            dependencies.AddSingleton<IFileSystem>(systemManagement.FileSystem);
            dependencies.AddSingleton<IFirewallManager>(systemManagement.FirewallManager);
            dependencies.AddSingleton<IPackageManager>(systemManagement.PackageManager);
            dependencies.AddSingleton<IProfileManager>(profileManager);
            dependencies.AddSingleton<ISshClientFactory>(sshClientFactory);
            dependencies.AddSingleton<IStateManager>(systemManagement.StateManager);
            dependencies.AddSingleton<ISystemInfo>(systemManagement);
            dependencies.AddSingleton<ISystemManagement>(systemManagement);
            dependencies.AddSingleton<ProcessManager>(systemManagement.ProcessManager);

            IEnumerable<IBlobManager> blobStores = this.InitializeBlobStoreManagers(platformSpecifics, apiClientManager, certificateManager);
            dependencies.AddSingleton<IEnumerable<IBlobManager>>(blobStores);

            IList<ILoggerProvider> loggerProviders = this.InitializeLoggerProviders(dependencies, telemetrySource?.ToString());
            ILogger logger = loggerProviders.Any() ? new LoggerFactory(loggerProviders).CreateLogger("VirtualClient") : NullLogger.Instance;
            systemManagement.SetLogger(logger);
            dependencies.AddSingleton<ILogger>(logger);

            if (this.KeyVaultStore != null)
            {
                IKeyVaultManager keyVaultManager = DependencyFactory.CreateKeyVaultManager(this.KeyVaultStore, certificateManager);
                dependencies.AddSingleton<IKeyVaultManager>(keyVaultManager);
            }

            // Add in any SSH targets to the dependencies.
            if (this.Targets?.Any() == true)
            {
                List<ISshClientProxy> sshClients = new List<ISshClientProxy>();
                foreach (string targetAgent in this.Targets)
                {
                    if (SshClientProxy.TryGetSshTargetInformation(targetAgent, out string host, out string username, out string password))
                    {
                        ISshClientProxy sshClient = sshClientFactory.CreateClient(host, username, password);
                        sshClients.Add(sshClient);
                    }
                }

                dependencies.AddSingleton<IEnumerable<ISshClientProxy>>(sshClients);
            }

            return dependencies;
        }

        /// <summary>
        /// Creates packages and content store providers.
        /// </summary>
        protected virtual IEnumerable<IBlobManager> InitializeBlobStoreManagers(PlatformSpecifics platformSpecifics, ApiClientManager apiClientManager, ICertificateManager certificateManager)
        {
            // TODO:
            // This logic is not in the right place. The initialization of the blob managers should be moved further upstream 
            // to the OptionFactory in the future. The OptionFactory is responsible for taking the command line options and creating the
            // appropriate dependency store references. It is additionally easier to test the logic in the option factory.
            //
            List<IBlobManager> blobStores = new List<IBlobManager>();

            // The Virtual Client supports a proxy API interface. When a proxy API is used, all dependencies/blobs will be download
            // through the proxy endpoint. All content/files will be uploaded through the proxy endpoint. All telemetry will be uploaded
            // the proxy endpoint (with the exception of file logging which remains as-is). This enables Virtual Client to support disconnected
            // scenarios where the system on which the Virtual Client is running does not have public internet access but can access a system
            // on the same local network that has that access (e.g. hardware manufacturing facility scenarios).
            if (this.ProxyApiUri != null)
            {
                X509Certificate2 certificate = null;
                if (EndpointUtility.TryParseCertificateReference(this.ProxyApiUri, out string issuer, out string subject))
                {
                    certificate = this.CertificateManager.GetCertificateFromStoreAsync(issuer, subject).GetAwaiter().GetResult();
                }

                IConvertible contentSource = null;
                IConvertible packageSource = null;
                this.Parameters?.TryGetValue(GlobalParameter.ContestStoreSource, out contentSource);
                this.Parameters?.TryGetValue(GlobalParameter.PackageStoreSource, out packageSource);

                ILogger debugLogger = DependencyFactory.CreateFileLoggerProvider(platformSpecifics.GetLogsPath("proxy-traces.log"), TimeSpan.FromSeconds(5), LogLevel.Warning)
                    .CreateLogger("Proxy");

                blobStores.Add(DependencyFactory.CreateProxyBlobManager(DependencyBlobStore.Content, this.ProxyApiUri, contentSource?.ToString(), debugLogger, certificate));
                blobStores.Add(DependencyFactory.CreateProxyBlobManager(DependencyBlobStore.Packages, this.ProxyApiUri, packageSource?.ToString(), debugLogger, certificate));

                // Enabling ApiClientManager to save Proxy API will allow downstream to access proxy endpoints as required.
                apiClientManager.GetOrCreateProxyApiClient(Guid.NewGuid().ToString(), this.ProxyApiUri, certificate);
            }
            else
            {
                if (this.ContentStore != null)
                {
                    IBlobManager contentBlobManager = DependencyFactory.CreateBlobManager(
                        DependencyStore.Content,
                        this.ContentStore,
                        certificateManager,
                        platformSpecifics);

                    blobStores.Add(contentBlobManager);
                }

                if (this.PackageStore != null)
                {
                    IBlobManager packageBlobManager = DependencyFactory.CreateBlobManager(
                        DependencyStore.Packages,
                        this.PackageStore,
                        certificateManager,
                        platformSpecifics);

                    blobStores.Add(packageBlobManager);
                }
            }

            return blobStores;
        }

        /// <summary>
        /// Creates a logger instance based on the specified configuration and loggers.
        /// </summary>
        protected virtual IList<ILoggerProvider> InitializeLoggerProviders(IServiceCollection dependencies, string source = null)
        {
            List<ILoggerProvider> loggingProviders = new List<ILoggerProvider>();
            IEnumerable<string> loggerDefinitions = this.GetLoggerDefinitions();
            LogLevel loggingLevel = this.LoggingLevel ?? LogLevel.Information;
            PlatformSpecifics platformSpecifics = dependencies.GetService<PlatformSpecifics>();
            IConfiguration configuration = dependencies.GetService<IConfiguration>();
            ICertificateManager certificateManager = dependencies.GetService<ICertificateManager>();

            foreach (string loggerDefinition in loggerDefinitions)
            {
                string loggerName = loggerDefinition;
                string loggerParameters = null;

                // e.g.
                // --logger=eventhub;sb://anynamespace.servicebus.net?cid=4F93d5a6-7833-4434-8a93-27b0d2ae624c&tid=77ab...
                // --logger=summary;../logs/{experimentId}-summary.txt
                int indexOfDelimiter = loggerDefinition.IndexOf(';');
                if (indexOfDelimiter >= 0)
                {
                    loggerName = loggerName.Substring(0, indexOfDelimiter).Trim();
                    loggerParameters = loggerDefinition.Substring(indexOfDelimiter + 1).Trim();
                }

                if (!string.IsNullOrWhiteSpace(loggerParameters))
                {
                    loggerParameters = this.EvaluatePathReplacements(loggerParameters, platformSpecifics);
                }

                switch (loggerName.ToLowerInvariant())
                {
                    case "console":
                        CommandBase.AddConsoleLogging(loggingProviders, loggingLevel);
                        break;

                    case "csv":
                        CommandBase.AddCsvLogging(loggingProviders, loggerParameters ?? platformSpecifics.Combine(platformSpecifics.LogsDirectory, "metrics.csv"));
                        break;

                    case "file":
                        CommandBase.AddFileLogging(loggingProviders, loggerParameters ?? platformSpecifics.LogsDirectory, configuration, loggingLevel);
                        break;

                    case "eventhub":
                        CommandBase.AddEventHubLogging(loggingProviders, loggerParameters, platformSpecifics, certificateManager, configuration, loggingLevel);
                        break;

                    case "proxy":
                        CommandBase.AddProxyApiLogging(loggingProviders, configuration, platformSpecifics, loggerParameters, certificateManager, source);
                        break;

                    case "summary":
                        CommandBase.AddSummaryLogging(loggingProviders, loggerParameters);
                        break;

                    default:
                        CommandBase.AddCustomLogging(loggingProviders, dependencies, loggerName, loggerParameters);
                        break;
                }
            }

            return loggingProviders;
        }

        /// <summary>
        /// Initializes and registers existing dependency packages and toolset packages on the system.
        /// </summary>
        /// <param name="packageManager">Provides package management facilities required to discover and register packages.</param>
        /// <param name="cancellationToken">A token that can be used to cancel the operations.</param>
        protected virtual async Task InitializePackagesAsync(IPackageManager packageManager, CancellationToken cancellationToken)
        {
            await packageManager.InitializePackagesAsync(cancellationToken);

            IEnumerable<DependencyPath> packages = await packageManager.DiscoverPackagesAsync(cancellationToken);

            if (packages?.Any() == true)
            {
                await packageManager.RegisterPackagesAsync(packages, cancellationToken);
            }
        }

        /// <summary>
        /// Sets environment variables for SDK process/script integrations.
        /// </summary>
        /// <param name="platformSpecifics">Provides platform-specific information.</param>
        protected void SetEnvironmentVariables(PlatformSpecifics platformSpecifics)
        {
            // We set environment variables at the process-level so that any child processes spawned by the Virtual Client will inherit these values.
            // This allows for script-based extensions to access these values without having to pass them in as parameters.
            platformSpecifics.SetEnvironmentVariable(EnvironmentVariable.SDK_CLIENT_ID, this.ClientId, EnvironmentVariableTarget.Process);
            platformSpecifics.SetEnvironmentVariable(EnvironmentVariable.SDK_EXPERIMENT_ID, this.ExperimentId, EnvironmentVariableTarget.Process);
            platformSpecifics.SetEnvironmentVariable(EnvironmentVariable.SDK_LOGS_DIR, platformSpecifics.LogsDirectory, EnvironmentVariableTarget.Process);

            if (this.Metadata?.Any() == true)
            {
                platformSpecifics.SetEnvironmentVariable(
                    EnvironmentVariable.SDK_METADATA, string.Join(";", this.Metadata.Select(entry => $"{entry.Key}={entry.Value}")),
                    EnvironmentVariableTarget.Process);
            }

            if (this.Parameters?.Any() == true)
            {
                platformSpecifics.SetEnvironmentVariable(
                    EnvironmentVariable.SDK_PARAMETERS, string.Join(";", this.Parameters.Select(entry => $"{entry.Key}={entry.Value}")),
                    EnvironmentVariableTarget.Process);
            }
        }

        /// <summary>
        /// Initializes the global/persistent telemetry properties that will be included
        /// with all telemetry emitted from the Virtual Client.
        /// </summary>
        /// <param name="args">The command line arguments.</param>
        protected virtual void SetGlobalTelemetryProperties(string[] args)
        {
            this.GetVersionInfo(out string platformVersion, out string extensionsVersion);

            EventContext.PersistentProperties.AddRange(new Dictionary<string, object>
            {
                [MetadataContract.ExperimentId] = this.ExperimentId,
                [MetadataContract.ClientId] = this.ClientId,
                [MetadataContract.ClientInstance] = this.ClientInstance.ToString().ToLowerInvariant(),
                [MetadataContract.AppVersion] = extensionsVersion ?? platformVersion,
                [MetadataContract.AppPlatformVersion] = platformVersion,
                [MetadataContract.ExecutionArguments] = SensitiveData.ObscureSecrets(string.Join(" ", args)),
                [MetadataContract.ExecutionSystem] = this.ExecutionSystem,
                [MetadataContract.OperatingSystemPlatform] = Environment.OSVersion.Platform.ToString(),
                [MetadataContract.PlatformArchitecture] = PlatformSpecifics.GetPlatformArchitectureName(Environment.OSVersion.Platform, RuntimeInformation.ProcessArchitecture),
            });

            IDictionary<string, IConvertible> safeParameters = this.Parameters?.ObscureSecrets();
            EventContext.PersistentProperties[MetadataContract.Parameters] = safeParameters;

            IDictionary<string, object> metadata = new Dictionary<string, object>();

            if (this.Metadata?.Any() == true)
            {
                this.Metadata.ToList().ForEach(entry =>
                {
                    metadata[entry.Key] = entry.Value;
                });
            }

            IDictionary<string, object> safeMetadata = metadata?.ObscureSecrets();
            EventContext.PersistentProperties[MetadataContract.DefaultCategory] = safeMetadata;
            MetadataContract.Persist(safeMetadata, MetadataContract.DefaultCategory);
        }

        /// <summary>
        /// Validates that sensitive directories used by the Virtual Client are contained within the
        /// application root directory.
        /// </summary>
        /// <param name="platformSpecifics">Provides platform-specific information.</param>
        /// <exception cref="NotSupportedException">One or more sensitive directories are not contained within the application root directory.</exception>
        protected void ValidatePathContainment(PlatformSpecifics platformSpecifics)
        {
            // Security:
            // For security reasons, certain directories cannot be outside of the Virtual Client application root directory.
            // This prevents malicious users from overwriting unintended directories/files on the system.
            string virtualClientRootDirectory = platformSpecifics.CurrentDirectory;

            if (!platformSpecifics.StateDirectory.StartsWith(virtualClientRootDirectory, StringComparison.OrdinalIgnoreCase))
            {
                throw new NotSupportedException(
                    $"The specified state directory '{platformSpecifics.StateDirectory}' is not contained within the Virtual Client root directory '{platformSpecifics.CurrentDirectory}'. " +
                    $"For security/containment the state directory cannot be outside of the Virtual Client root directory. Please specify a state directory that is contained within the Virtual Client root directory.");
            }
        }

        private static void AddConsoleLogging(List<ILoggerProvider> loggerProviders, LogLevel level)
        {
            loggerProviders.Add(new VirtualClient.Logging.ConsoleLoggerProvider(level)
                .HandleTraces());
        }

        private static void AddCsvLogging(List<ILoggerProvider> loggingProviders, string csvFilePath)
        {
            ILoggerProvider csvProvider = DependencyFactory.CreateCsvFileLoggerProvider(csvFilePath);

            if (csvProvider != null)
            {
                loggingProviders.Add(csvProvider);
            }
        }

        private static void AddCustomLogging(List<ILoggerProvider> loggingProviders, IServiceCollection dependencies, string loggerName, string loggerParameters)
        {
            Type[] supportedConstructor1Types = new Type[]
            {
                typeof(string)
            };

            Type[] supportedConstructor2Types = new Type[]
            {
                typeof(IServiceCollection),
                typeof(string)
            };

            List<Type> loggerProviderTypes = new List<Type>();

            if (ComponentTypeCache.Instance.TryGetComponentType(loggerName, out Type providerType))
            {
                loggerProviderTypes.Add(providerType);
            }
            else if (ComponentTypeCache.Instance.TryGetComponentTypes(typeof(ILoggerProvider), loggerName, out IEnumerable<Type> providerTypes))
            {
                loggerProviderTypes.AddRange(providerTypes);
            }
            else
            {
                throw new TypeLoadException(
                    $"The specified logger provider '{loggerName}' or alias is not supported. It may not be a valid {nameof(ILoggerProvider)} implementation " +
                    $"or is not defined in the extensions assemblies provided to the application.");
            }

            foreach (Type loggerProviderType in loggerProviderTypes)
            {
                ConstructorInfo constructor2 = loggerProviderType.GetConstructor(supportedConstructor2Types);
                if (constructor2 != null)
                {
                    loggingProviders.Add((ILoggerProvider)Activator.CreateInstance(loggerProviderType, dependencies, loggerParameters));
                    continue;
                }

                ConstructorInfo constructor1 = loggerProviderType.GetConstructor(supportedConstructor1Types);
                if (constructor1 != null)
                {
                    loggingProviders.Add((ILoggerProvider)Activator.CreateInstance(loggerProviderType, loggerParameters));
                    continue;
                }

                throw new TypeLoadException(
                    $"The specified logger provider '{loggerName}' does not implement a supported constructor. A logger provider extension must implement " +
                    $"at least one of two supported constructors: new(string) or new(IServiceCollection, string).");
            }
        }

        private static void AddEventHubLogging(List<ILoggerProvider> loggingProviders, string endpoint, PlatformSpecifics platformSpecifics, ICertificateManager certificateManager, IConfiguration configuration, LogLevel level)
        {
            EventHubLogSettings settings = configuration.GetSection(nameof(EventHubLogSettings)).Get<EventHubLogSettings>();

            if (settings.IsEnabled)
            {
                IEnumerable<ILoggerProvider> eventHubProviders = DependencyFactory.CreateEventHubLoggerProviders(endpoint, settings, level, certificateManager, platformSpecifics);
                loggingProviders.AddRange(eventHubProviders);
            }
        }

        private static void AddFileLogging(List<ILoggerProvider> loggingProviders, string logDirectory, IConfiguration configuration, LogLevel level)
        {
            IEnumerable<ILoggerProvider> logProviders = DependencyFactory.CreateFileLoggerProviders(
                logDirectory,
                FileLogSettings.Default(),
                level);

            if (logProviders?.Any() == true)
            {
                loggingProviders.AddRange(logProviders);
            }
        }

        private static void AddProxyApiLogging(List<ILoggerProvider> loggingProviders, IConfiguration configuration, PlatformSpecifics specifics, string parameters, ICertificateManager certificateManager, string source = null)
        {
            ILogger debugLogger = DependencyFactory.CreateFileLoggerProvider(specifics.GetLogsPath("proxy-traces.log"), TimeSpan.FromSeconds(5), LogLevel.Warning)
                    .CreateLogger("Proxy");

            if (!string.IsNullOrEmpty(parameters))
            {
                Uri proxyApiUri = new Uri(parameters);

                X509Certificate2 certificate = null;
                if (EndpointUtility.TryParseCertificateReference(proxyApiUri, out string issuer, out string subject))
                {
                    certificate = certificateManager.GetCertificateFromStoreAsync(issuer, subject).GetAwaiter().GetResult();
                }

                VirtualClientProxyApiClient proxyApiClient = DependencyFactory.CreateVirtualClientProxyApiClient(proxyApiUri, certificate: certificate);
                ProxyTelemetryChannel telemetryChannel = DependencyFactory.CreateProxyTelemetryChannel(proxyApiClient, debugLogger);

                loggingProviders.Add(new ProxyLoggerProvider(telemetryChannel, source));
            }
        }

        private static void AddSummaryLogging(List<ILoggerProvider> loggingProviders, string logFilePath)
        {
            ILoggerProvider summaryLoggerProvider = new SummaryFileLoggerProvider(logFilePath);
            loggingProviders.Add(summaryLoggerProvider);
        }

        private void CreateCoreDirectories(PlatformSpecifics platformSpecifics, IFileSystem fileSystem)
        {
            // Core Directories:
            // - logs
            // - packages
            // - temp

            if (!fileSystem.Directory.Exists(platformSpecifics.LogsDirectory))
            {
                fileSystem.Directory.CreateDirectory(platformSpecifics.LogsDirectory);
            }

            if (!fileSystem.Directory.Exists(platformSpecifics.PackagesDirectory))
            {
                fileSystem.Directory.CreateDirectory(platformSpecifics.PackagesDirectory);
            }

            if (!fileSystem.Directory.Exists(platformSpecifics.TempDirectory))
            {
                fileSystem.Directory.CreateDirectory(platformSpecifics.TempDirectory);
            }
        }

        private string EvaluatePathReplacements(string path, PlatformSpecifics platformSpecifics)
        {
            if (this.pathReplacements == null)
            {
                // Support placeholder replacements (e.g. {experimentId}, {agentId}).
                this.pathReplacements = new Dictionary<string, IConvertible>(StringComparer.OrdinalIgnoreCase)
                {
                    { "experimentId", this.ExperimentId },
                    { "agentId", this.ClientId },
                    { "clientId", this.ClientId },
                    { "clientInstance", this.ClientInstance.ToString() },

                    // Default directory/path placeholders are supported as well.
                    { "logDir", platformSpecifics.LogsDirectory },
                    { "packageDir", platformSpecifics.PackagesDirectory },
                    { "stateDir", platformSpecifics.StateDirectory },
                    { "tempDir", platformSpecifics.TempDirectory },
                    { "timestamp", VirtualClientRuntime.ExecutionStartTime.ToString("yyyy.MM.dd_hh.mm.ss") }
                };

                if (this.Metadata?.Any() == true)
                {
                    this.pathReplacements.AddRange(this.Metadata);
                }
            }

            return FileContext.ResolvePathTemplate(path, this.pathReplacements, throwIfNotMatched: true);
        }
    }
}
