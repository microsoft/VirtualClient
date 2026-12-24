// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

namespace VirtualClient.Actions
{
    using System;
    using System.Collections.Generic;
    using System.ComponentModel;
    using System.Globalization;
    using System.IO;
    using System.IO.Abstractions;
    using System.Linq;
    using System.Runtime.InteropServices;
    using System.Security.Cryptography;
    using System.Text;
    using System.Text.RegularExpressions;
    using System.Threading;
    using System.Threading.Tasks;
    using global::VirtualClient.Common;
    using global::VirtualClient.Common.Extensions;
    using global::VirtualClient.Common.ProcessAffinity;
    using global::VirtualClient.Common.Telemetry;
    using global::VirtualClient.Contracts;
    using Microsoft.Extensions.DependencyInjection;
    using Microsoft.Extensions.Logging;
    using VirtualClient.Contracts.Metadata;

    /// <summary>
    /// Routes SPEC CPU execution to the executor matching the package version and provides common execution behavior.
    /// </summary>
    [SupportedPlatforms("linux-arm64,linux-x64,win-arm64,win-x64")]
    public class SpecCpuExecutor : VirtualClientComponent
    {
        /// <summary>
        /// Feature flag that enables CSV result parsing.
        /// </summary>
        protected const string FeatureFlagUseCsvResults = "UseCsvResults";

        private const string SpecCpuRunShell = "runspeccpu.sh";
        private const string SpecCpuRunBat = "runspeccpu.bat";

        private IFileSystem fileSystem;
        private IPackageManager packageManager;
        private IStateManager stateManager;
        private ISystemManagement systemManager;
        private string tuning;

        /// <summary>
        /// Initializes a new instance of the <see cref="SpecCpuExecutor"/> class.
        /// </summary>
        /// <param name="dependencies">Provides required dependencies to the component.</param>
        /// <param name="parameters">Parameters defined in the profile or supplied on the command line.</param>
        public SpecCpuExecutor(IServiceCollection dependencies, IDictionary<string, IConvertible> parameters)
            : base(dependencies, parameters)
        {
            this.InitializeServices();
        }

        /// <summary>
        /// Initializes a new instance of the <see cref="SpecCpuExecutor"/> class from an existing component.
        /// </summary>
        /// <param name="component">The component to copy.</param>
        protected SpecCpuExecutor(SpecCpuExecutor component)
            : base(component)
        {
            this.InitializeServices();
        }

        /// <summary>
        /// The name of SPEC CPU profile, e.g. intrate, fpspeed.
        /// </summary>
        public string SpecProfile
        {
            get
            {
                this.Parameters.TryGetValue(nameof(SpecCpuExecutor.SpecProfile), out IConvertible profileName);
                return profileName?.ToString();
            }
        }

        /// <summary>
        /// List of benchmarks to run.
        /// </summary>
        public string Benchmarks
        {
            get
            {
                this.Parameters.TryGetValue(nameof(SpecCpuExecutor.Benchmarks), out IConvertible benchmarks);
                return benchmarks?.ToString();
            }
        }

        /// <summary>
        /// Whether SPEC CPU runs base tuning or base+peak tuning.
        /// </summary>
        public bool RunPeak
        {
            get
            {
                return this.Parameters.GetValue<bool>(nameof(SpecCpuExecutor.RunPeak));
            }
        }

        /// <summary>
        /// Base optimizing flags.
        /// Recommended default: -g -O3 -march=native.
        /// </summary>
        public string BaseOptimizingFlags
        {
            get
            {
                return this.Parameters.GetValue<string>(nameof(SpecCpuExecutor.BaseOptimizingFlags), "-g -O3 -march=native");
            }
        }

        /// <summary>
        /// Iteration count.
        /// Recommended default: 2.
        /// </summary>
        public int IterationCount
        {
            get
            {
                return this.Parameters.GetValue<int>(new string[] { nameof(SpecCpuExecutor.IterationCount), "Iterations" }, 2);
            }
        }

        /// <summary>
        /// Peak optimizing flags.
        /// Recommended default: -g -Ofast -march=native -flto.
        /// </summary>
        public string PeakOptimizingFlags
        {
            get
            {
                return this.Parameters.GetValue<string>(nameof(SpecCpuExecutor.PeakOptimizingFlags), "-g -Ofast -march=native -flto");
            }
        }

        /// <summary>
        /// Thread count.
        /// </summary>
        public int ThreadCount
        {
            get
            {
                return this.Parameters.GetValue<int>(new string[] { nameof(SpecCpuExecutor.ThreadCount), "Threads" }, Environment.ProcessorCount);
            }
        }

        /// <summary>
        /// Copy count.
        /// </summary>
        public int CopyCount
        {
            get
            {
                return this.Parameters.GetValue<int>(new string[] { nameof(SpecCpuExecutor.CopyCount), "Copies" }, Environment.ProcessorCount);
            }
        }

        /// <summary>
        /// Optional list of physical CPU IDs to assign to SPECrate copies, one CPU per copy.
        /// Set to "symmetric" (case-insensitive) to select CPUs evenly across NUMA nodes automatically.
        /// For two 48-CPU NUMA nodes (CPUs 0-47 and 48-95):
        /// 2 copies: NumaProcessorAffinity=0,48;
        /// 4 copies: NumaProcessorAffinity=0,1,48,49;
        /// 40 copies: NumaProcessorAffinity=0-19,48-67.
        /// For three 32-CPU NUMA nodes (CPUs 0-31, 32-63, and 64-95):
        /// 3 copies: NumaProcessorAffinity=0,32,64;
        /// 40 copies: NumaProcessorAffinity=0-13,32-44,64-76.
        /// </summary>
        public string NumaProcessorAffinity
        {
            get
            {
                return this.Parameters.GetValue<string>(nameof(SpecCpuExecutor.NumaProcessorAffinity), string.Empty);
            }
        }

        /// <summary>
        /// When enabled, distributes SPECrate copies as evenly as available CPUs allow across NUMA nodes,
        /// assigning one CPU per copy using numactl.
        /// Defaults to false unless NumaProcessorAffinity is "symmetric"; cannot be combined with manual CPU IDs.
        /// </summary>
        public bool EnableNumaProcessorAffinitySymmetric
        {
            get
            {
                return string.Equals(this.NumaProcessorAffinity, "symmetric", StringComparison.OrdinalIgnoreCase)
                    || this.Parameters.GetValue<bool>(nameof(SpecCpuExecutor.EnableNumaProcessorAffinitySymmetric), false);
            }
        }

        /// <summary>
        /// A feature flag to apply. For example 'UseCsvResults' can be used to parse the CSV file results vs. the standard output.
        /// The CSV results have finer-grained results with additional significant figures.
        /// </summary>
        public string FeatureFlag
        {
            get
            {
                string featureFlag = SpecCpuExecutor.FeatureFlagUseCsvResults;
                if (this.Parameters.TryGetValue(nameof(this.FeatureFlag), out IConvertible flag) && !string.IsNullOrWhiteSpace(flag?.ToString()))
                {
                    featureFlag = flag.ToString();
                }

                return featureFlag;
            }
        }

        /// <summary>
        /// The path to the SPEC CPU package.
        /// </summary>
        protected string PackageDirectory { get; set; }

        /// <summary>
        /// The path to the directory where SPEC CPU writes result files.
        /// </summary>
        protected string ResultsDirectory { get; set; }

        /// <summary>
        /// Creates the version-specific SPEC CPU executor.
        /// </summary>
        protected virtual SpecCpuExecutor CreateExecutor()
        {
            if (this.PackageName?.Contains("2026", StringComparison.OrdinalIgnoreCase) == true)
            {
                return new SpecCpu2026Executor(this);
            }

            if (this.PackageName?.Contains("2017", StringComparison.OrdinalIgnoreCase) == true)
            {
                return new SpecCpu2017Executor(this);
            }

            throw new WorkloadException(
                $"The SPEC CPU package name '{this.PackageName}' does not identify a supported version. The package name must contain '2017' or '2026'.",
                ErrorReason.InvalidProfileDefinition);
        }

        /// <inheritdoc/>
        protected override async Task ExecuteAsync(EventContext telemetryContext, CancellationToken cancellationToken)
        {
            using (SpecCpuExecutor executor = this.CreateExecutor())
            {
                await executor.ExecuteAsync(cancellationToken).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Executes the common SPEC CPU workload flow.
        /// </summary>
        /// <param name="telemetryContext">Provides context information for telemetry events.</param>
        /// <param name="cancellationToken">A token that can be used to cancel the operation.</param>
        protected async Task ExecuteSpecCpuAsync(EventContext telemetryContext, CancellationToken cancellationToken)
        {
            string stage = "Configuration";
            try
            {
                using (BackgroundOperations profiling = BackgroundOperations.BeginProfiling(this, cancellationToken))
                {
                    if (this.EnableNumaProcessorAffinitySymmetric)
                    {
                        stage = "SymmetricAffinityConfiguration";
                        this.Parameters[nameof(this.EnableNumaProcessorAffinitySymmetric)] = true;
                        string affinity = await this.GetSymmetricNumaProcessorAffinityAsync(cancellationToken);
                        this.Parameters[nameof(this.NumaProcessorAffinity)] = affinity;
                        string affinityRanges = new LinuxProcessAffinityConfiguration(ProcessAffinityConfiguration.ParseCoreList(affinity)).NumactlCoreSpec;
                        this.MetadataContract.Add(nameof(this.NumaProcessorAffinity), affinityRanges, MetadataContract.ScenarioCategory);
                        this.MetadataContract.Apply(telemetryContext);
                        this.LogSpecCpuStep(telemetryContext, "SymmetricAffinitySelected", ("cpuIds", affinity));
                    }

                    string configurationFile = this.GetConfigurationFileName();
                    if (!string.IsNullOrWhiteSpace(this.NumaProcessorAffinity))
                    {
                        stage = "AffinityConfiguration";
                        configurationFile = await this.WritePinnedSpecCpuConfigAsync(telemetryContext, cancellationToken);
                    }

                    this.LogSpecCpuStep(telemetryContext, "ConfigSelected", ("configurationFile", configurationFile));
                    string commandLineArguments = this.GetCommandLineArguments(configurationFile);

                    string command;
                    string commandArguments;

                    if (this.Platform == PlatformID.Unix)
                    {
                        command = "bash";
                        commandArguments = $"{SpecCpuExecutor.SpecCpuRunShell} \"{commandLineArguments}\"";
                    }
                    else
                    {
                        command = "cmd";
                        commandArguments = $"/c {SpecCpuExecutor.SpecCpuRunBat} {commandLineArguments}";
                    }

                    stage = "Run";
                    this.LogSpecCpuStep(telemetryContext, "RunStarted", ("configurationFile", configurationFile), ("command", command), ("arguments", commandArguments));
                    DateTime runStart = DateTime.UtcNow;
                    using (IProcessProxy process = await this.ExecuteCommandAsync(
                        command,
                        commandArguments,
                        this.PackageDirectory,
                        telemetryContext,
                        cancellationToken,
                        runElevated: false))
                    {
                        if (!cancellationToken.IsCancellationRequested)
                        {
                            await this.LogProcessDetailsAsync(process, telemetryContext, "SPECcpu", logToFile: true);
                            this.LogSpecCpuStep(telemetryContext, "RunCompleted", ("configurationFile", configurationFile), ("exitCode", process.ExitCode), ("durationMs", (DateTime.UtcNow - runStart).TotalMilliseconds));
                            process.ThrowIfWorkloadFailed();

                            stage = "Metrics";
                            this.MetadataContract.AddForScenario($"SPECcpu/{this.SpecProfile}", process.FullCommand(), toolVersion: null);
                            this.MetadataContract.Apply(telemetryContext);
                            await this.CaptureMetricsAsync(process, commandLineArguments, telemetryContext, cancellationToken);
                        }
                    }
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                this.LogSpecCpuStep(telemetryContext, "Cancelled", ("stage", stage));
                throw;
            }
            catch (Exception exc)
            {
                this.LogSpecCpuFailure(telemetryContext, stage, exc);
                throw;
            }
            finally
            {
                if (!cancellationToken.IsCancellationRequested)
                {
                    await this.RequestLogUploadsAsync(cancellationToken);
                }
            }
        }

        /// <summary>
        /// Initializes the common SPEC CPU package and installation flow.
        /// </summary>
        /// <param name="telemetryContext">Provides context information for telemetry events.</param>
        /// <param name="cancellationToken">A token that can be used to cancel the operation.</param>
        protected async Task InitializeSpecCpuAsync(EventContext telemetryContext, CancellationToken cancellationToken)
        {
            string stage = "PackageLookup";
            try
            {
                this.LogSpecCpuStep(telemetryContext, "PackageLookupStarted", ("packageName", this.PackageName));
                DependencyPath workloadPackage = await this.packageManager.GetPackageAsync(this.PackageName, CancellationToken.None);

                if (workloadPackage == null)
                {
                    throw new DependencyException(
                        $"The expected package '{this.PackageName}' does not exist on the system or is not registered.",
                        ErrorReason.WorkloadDependencyMissing);
                }

                this.PackageDirectory = workloadPackage.Path;
                this.ResultsDirectory = this.Combine(this.PackageDirectory, "result");
                this.LogSpecCpuStep(telemetryContext, "PackageReady", ("packageName", this.PackageName));

                // Clean any previous results from the system.
                if (this.fileSystem.Directory.Exists(this.ResultsDirectory))
                {
                    await this.fileSystem.Directory.DeleteAsync(this.ResultsDirectory);
                    this.fileSystem.Directory.CreateDirectory(this.ResultsDirectory);
                }

                stage = "Setup";
                string imageFile = this.GetIsoFilePath(workloadPackage);
                telemetryContext.AddContext(nameof(imageFile), imageFile);

                this.LogSpecCpuStep(telemetryContext, "SetupStarted", ("imageFile", Path.GetFileName(imageFile)));
                await this.SetupSpecCpuAsync(imageFile, telemetryContext, cancellationToken);
                this.LogSpecCpuStep(telemetryContext, "SetupCompleted");
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                this.LogSpecCpuStep(telemetryContext, "Cancelled", ("stage", stage));
                throw;
            }
            catch (Exception exc)
            {
                this.LogSpecCpuFailure(telemetryContext, stage, exc);
                throw;
            }
        }

        /// <summary>
        /// Creates the metrics parser for SPEC CPU results.
        /// </summary>
        /// <param name="results">The raw result content.</param>
        /// <param name="csv">True when the results are CSV formatted.</param>
        /// <returns>A parser for the results.</returns>
        protected virtual MetricsParser CreateMetricsParser(string results, bool csv)
        {
            return new SpecCpuMetricsParser(results, csv);
        }

        /// <summary>
        /// Gets the SPEC CPU version implemented by the executor.
        /// </summary>
        /// <returns>The SPEC CPU version.</returns>
        protected virtual string GetSpecCpuVersion()
        {
            throw new WorkloadException(
                "A SPEC CPU version has not been defined.",
                ErrorReason.NotSupported);
        }

        /// <summary>
        /// Gets the configuration file name for the current platform and architecture.
        /// </summary>
        /// <returns>The configuration file name.</returns>
        protected virtual string GetConfigurationFileName()
        {
            switch ((this.Platform, this.CpuArchitecture))
            {
                case (PlatformID.Unix, Architecture.X64):
                    return $"vc-linux-x64-{this.GetSpecCpuVersion()}.cfg";

                case (PlatformID.Unix, Architecture.Arm64):
                    return $"vc-linux-arm64-{this.GetSpecCpuVersion()}.cfg";

                case (PlatformID.Win32NT, Architecture.X64):
                    return $"vc-win-x64-{this.GetSpecCpuVersion()}.cfg";

                case (PlatformID.Win32NT, Architecture.Arm64):
                    return $"vc-win-arm64-{this.GetSpecCpuVersion()}.cfg";

                default:
                    throw new WorkloadException(
                        $"Current CPU architecture '{this.CpuArchitecture}' is not supported for SPEC CPU.",
                        ErrorReason.NotSupported);
            }
        }

        /// <summary>
        /// Gets the search pattern used by the SPEC CPU version for result files.
        /// </summary>
        /// <param name="extension">The result file extension, or <see langword="null"/> to match all result files.</param>
        /// <returns>The result file search pattern.</returns>
        protected virtual string GetResultsFileSearchPattern(string extension = null)
        {
            throw new WorkloadException(
                "A SPEC CPU result file search pattern has not been defined.",
                ErrorReason.NotSupported);
        }

        /// <summary>
        /// Gets the state ID used to track installation of the SPEC CPU package.
        /// </summary>
        /// <returns>A state ID scoped to the package name and SPEC CPU version.</returns>
        protected virtual string GetInstallationStateId()
        {
            return $"{nameof(SpecCpuState)}-{this.GetSpecCpuVersion()}-{this.PackageName?.Trim().ToLowerInvariant()}";
        }

        /// <summary>
        /// Applies version-specific changes to the configuration template.
        /// </summary>
        /// <param name="templateText">The configuration template text.</param>
        /// <param name="cancellationToken">A token that can be used to cancel the operation.</param>
        /// <returns>The customized configuration template.</returns>
        protected virtual Task<string> CustomizeConfigurationAsync(string templateText, CancellationToken cancellationToken)
        {
            return Task.FromResult(templateText);
        }

        /// <summary>
        /// Gets the installed compiler major version.
        /// </summary>
        /// <param name="compilerName">The compiler executable name.</param>
        /// <param name="cancellationToken">A token that can be used to cancel the operation.</param>
        /// <returns>The compiler major version, or an empty string if it cannot be determined.</returns>
        protected async Task<string> GetInstalledCompilerDumpVersionAsync(string compilerName, CancellationToken cancellationToken)
        {
            string version = string.Empty;

            using (IProcessProxy process = this.systemManager.ProcessManager.CreateElevatedProcess(this.Platform, compilerName, "-dumpversion"))
            {
                try
                {
                    await process.StartAndWaitAsync(cancellationToken);

                    if (!cancellationToken.IsCancellationRequested)
                    {
                        version = process.StandardOutput.ToString().Trim().Split(".")[0];
                    }
                }
                catch
                {
                    version = string.Empty;
                }
            }

            return version;
        }

        private void InitializeServices()
        {
            this.systemManager = this.Dependencies.GetService<ISystemManagement>();
            this.packageManager = this.systemManager.PackageManager;
            this.stateManager = this.systemManager.StateManager;
            this.fileSystem = this.systemManager.FileSystem;
            this.tuning = this.RunPeak ? "all" : "base";
        }

        private string GetIsoFilePath(DependencyPath workloadPackage)
        {
            string[] isoFiles = this.fileSystem.Directory.GetFiles(workloadPackage.Path, "*.iso", SearchOption.TopDirectoryOnly);

            if (isoFiles?.Any() != true)
            {
                throw new DependencyException(
                    $"SPEC CPU .iso/image file not found in the expected package directory path '{this.PackageDirectory}'.",
                    ErrorReason.DependencyNotFound);
            }
            else if (isoFiles.Length > 1)
            {
                throw new DependencyException(
                   $"Ambiguous scenario. Multiple SPEC CPU .iso/image files were found in the expected package directory path '{this.PackageDirectory}'.",
                   ErrorReason.DependencyNotFound);
            }

            return isoFiles.First();
        }

        private async Task SetupSpecCpuAsync(string isoFilePath, EventContext telemetryContext, CancellationToken cancellationToken)
        {
            string stateId = this.GetInstallationStateId();
            SpecCpuState state = await this.stateManager.GetStateAsync<SpecCpuState>(stateId, cancellationToken)
                ?? new SpecCpuState();

            this.LogSpecCpuStep(telemetryContext, "SetupStateRead", ("alreadyInitialized", state.SpecCpuInitialized));
            if (state.SpecCpuInitialized)
            {
                return;
            }

            this.LogSpecCpuStep(telemetryContext, "InstallationStarted");
            string mountPath = this.PlatformSpecifics.Combine(this.PlatformSpecifics.GetPackagePath(), "speccpu_mount");
            this.fileSystem.Directory.CreateDirectory(mountPath);

            if (this.Platform == PlatformID.Unix)
            {
                await this.LinuxSetupAsync(isoFilePath, mountPath, telemetryContext, cancellationToken);
            }
            else
            {
                await this.WindowsSetupAsync(isoFilePath, telemetryContext, cancellationToken);
            }

            state.SpecCpuInitialized = true;
            await this.stateManager.SaveStateAsync<SpecCpuState>(stateId, state, cancellationToken);
            this.LogSpecCpuStep(telemetryContext, "InstallationCompleted");
        }

        private async Task LinuxSetupAsync(
            string isoFilePath,
            string mountPath,
            EventContext telemetryContext,
            CancellationToken cancellationToken)
        {
            IEnumerable<(string Command, string Arguments, string WorkingDirectory, bool WriteConfiguration)> commands =
            [
                ("mount", $"-t iso9660 -o ro,exec,loop {isoFilePath} {mountPath}", this.PackageDirectory, false),
                ("./install.sh", $"-f -d {this.PackageDirectory}", mountPath, true),
                ("chmod", $"-R ugo=rwx {this.PackageDirectory}", this.PackageDirectory, false),
                ("umount", mountPath, this.PackageDirectory, false)
            ];

            foreach ((string command, string arguments, string workingDirectory, bool writeConfiguration) in commands)
            {
                using (IProcessProxy process = await this.ExecuteCommandAsync(
                    command,
                    arguments,
                    workingDirectory,
                    telemetryContext,
                    cancellationToken,
                    runElevated: true).ConfigureAwait(false))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    await this.LogProcessDetailsAsync(process, telemetryContext, logToFile: true).ConfigureAwait(false);
                    process.ThrowIfWorkloadFailed();
                }

                if (writeConfiguration)
                {
                    await this.WriteSpecCpuConfigAsync(cancellationToken);
                }
            }
        }

        private async Task WindowsSetupAsync(
            string isoFilePath,
            EventContext telemetryContext,
            CancellationToken cancellationToken)
        {
            IEnumerable<(string Command, string Arguments, bool CaptureOutput)> preparationCommands =
            [
                ("powershell", $"-Command \"Mount-DiskImage -ImagePath {isoFilePath}\"", false),
                ("powershell", $"-Command \"(Get-DiskImage -ImagePath {isoFilePath}| Get-Volume).DriveLetter\"", true)
            ];

            string driveLetter = null;
            foreach ((string command, string arguments, bool captureOutput) in preparationCommands)
            {
                using (IProcessProxy process = await this.ExecuteCommandAsync(
                    command,
                    arguments,
                    this.PackageDirectory,
                    telemetryContext,
                    cancellationToken,
                    runElevated: true).ConfigureAwait(false))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    await this.LogProcessDetailsAsync(process, telemetryContext, logToFile: true).ConfigureAwait(false);
                    process.ThrowIfWorkloadFailed();

                    if (captureOutput)
                    {
                        driveLetter = process.StandardOutput.ToString().Trim();
                    }
                }
            }

            IEnumerable<(string Command, string Arguments, bool WriteConfiguration)> installationCommands =
            [
                ("cmd", $"/c echo 1 | {this.PlatformSpecifics.Combine($"{driveLetter}:", "install.bat")} {this.PackageDirectory}", true),
                ("powershell", $"-Command \"Dismount-DiskImage -ImagePath {isoFilePath}\"", false)
            ];

            foreach ((string command, string arguments, bool writeConfiguration) in installationCommands)
            {
                using (IProcessProxy process = await this.ExecuteCommandAsync(
                    command,
                    arguments,
                    this.PackageDirectory,
                    telemetryContext,
                    cancellationToken,
                    runElevated: true).ConfigureAwait(false))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    await this.LogProcessDetailsAsync(process, telemetryContext, logToFile: true).ConfigureAwait(false);
                    process.ThrowIfWorkloadFailed();
                }

                if (writeConfiguration)
                {
                    await this.WriteSpecCpuConfigAsync(cancellationToken);
                }
            }
        }

        private async Task CaptureMetricsAsync(
            IProcessProxy process,
            string commandArguments,
            EventContext telemetryContext,
            CancellationToken cancellationToken)
        {
            if (!cancellationToken.IsCancellationRequested)
            {
                bool useCsv = string.Equals(this.FeatureFlag, SpecCpuExecutor.FeatureFlagUseCsvResults, StringComparison.OrdinalIgnoreCase);
                string extension = useCsv ? "csv" : "txt";
                string[] outputFiles = this.fileSystem.Directory.GetFiles(
                    this.ResultsDirectory,
                    this.GetResultsFileSearchPattern(extension),
                    SearchOption.TopDirectoryOnly);

                Dictionary<string, DateTime> logEndTimes = null;
                int metricCount = 0;
                foreach (string file in outputFiles)
                {
                    KeyValuePair<string, string> results = await this.LoadResultsAsync(file, cancellationToken);
                    await this.LogProcessDetailsAsync(process, telemetryContext, "SPECcpu", results: results);

                    MetricsParser parser = this.CreateMetricsParser(results.Value, useCsv);
                    IList<Metric> metrics = parser.Parse();
                    Dictionary<string, DateTime> rawEndTimes = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
                    string rawFile = Path.ChangeExtension(file, ".rsf");
                    string rawResults = null;
                    if (this.fileSystem.File.Exists(rawFile))
                    {
                        rawResults = await this.fileSystem.File.ReadAllTextAsync(rawFile, cancellationToken);
                        SpecCpuMetricsParser.ParseBenchmarkEndTimes(rawResults, rawEndTimes, rawResults: true);
                    }

                    if (logEndTimes == null && metrics.Any(metric => metric.Name.StartsWith("SPECcpu-", StringComparison.OrdinalIgnoreCase)
                        && !rawEndTimes.ContainsKey(metric.Name)))
                    {
                        logEndTimes = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
                        foreach (string logFile in this.fileSystem.Directory.GetFiles(
                            this.ResultsDirectory,
                            this.GetResultsFileSearchPattern("log"),
                            SearchOption.TopDirectoryOnly))
                        {
                            string log = await this.fileSystem.File.ReadAllTextAsync(logFile, cancellationToken);
                            SpecCpuMetricsParser.ParseBenchmarkEndTimes(log, logEndTimes, rawResults: false);
                        }
                    }

                    if (rawResults != null)
                    {
                        SpecCpuMetricsParser.ApplyBasePeakEndTimes(rawResults, rawEndTimes, logEndTimes);
                    }

                    metrics.LogConsole(this.Scenario, "SPECcpu");
                    metricCount += metrics.Count;

                    foreach (Metric metric in metrics)
                    {
                        metric.Categorization = $"{this.SpecProfile}-{this.tuning}";
                        if (rawEndTimes.TryGetValue(metric.Name, out DateTime endTime)
                            || (logEndTimes != null && logEndTimes.TryGetValue(metric.Name, out endTime)))
                        {
                            metric.EndTime = endTime;
                        }

                        this.Logger.LogMetric(
                            metric,
                            toolName: "SPECcpu",
                            scenarioName: this.Scenario,
                            process.StartTime,
                            metric.EndTime == DateTime.MinValue ? process.ExitTime : metric.EndTime,
                            commandArguments,
                            telemetryContext,
                            this.Tags);
                    }
                }

                this.LogSpecCpuStep(telemetryContext, "MetricsCaptured", ("resultFileCount", outputFiles.Length), ("metricCount", metricCount), ("format", useCsv ? "csv" : "txt"));
            }
        }

        private async Task RequestLogUploadsAsync(CancellationToken cancellationToken)
        {
            if (this.TryGetContentStoreManager(out IBlobManager blobManager))
            {
                string[] outputFiles = this.fileSystem.Directory.GetFiles(
                    this.ResultsDirectory,
                    this.GetResultsFileSearchPattern(),
                    SearchOption.TopDirectoryOnly);

                if (outputFiles?.Any() == true)
                {
                    IEnumerable<IFileInfo> files = outputFiles
                        .Select(path => this.fileSystem.FileInfo.New(path));

                    IEnumerable<FileUploadDescriptor> descriptors = files
                        .Select(file => this.CreateFileUploadDescriptor(new FileContext(
                            file,
                            HttpContentType.PlainText,
                            Encoding.UTF8.WebName,
                            this.ExperimentId,
                            this.AgentId,
                            "speccpu",
                            this.Scenario,
                            null,
                            this.Roles?.FirstOrDefault())));

                    foreach (FileUploadDescriptor descriptor in descriptors)
                    {
                        await this.RequestFileUploadAsync(descriptor);
                    }
                }
            }
        }

        private string GetCommandLineArguments(string configurationFile)
        {
            List<string> suites = new List<string> { "intrate", "intspeed", "fprate", "fpspeed" };
            string command = $"--config {configurationFile} --iterations {this.IterationCount} --copies {this.CopyCount} --threads {this.ThreadCount} --tune {this.tuning}";

            bool reportable = this.Platform == PlatformID.Unix
                && suites.Contains(this.Benchmarks.ToLowerInvariant())
                && (this.IterationCount == 2 || this.IterationCount == 3);

            command = reportable ? $"{command} --reportable" : $"{command} --noreportable";
            return $"{command} {this.Benchmarks}";
        }

        /// <summary>
        /// Reads numactl --hardware and takes the lowest CPU IDs from each node in round-robin order,
        /// distributing copies as evenly as node capacity allows. Returns a comma-separated list
        /// containing one CPU per <see cref="CopyCount"/>.
        /// </summary>
        /// <remarks>
        /// For two 48-CPU nodes (0-47, 48-95), 2 copies select 0 and 48; 4 copies select 0, 1, 48, 49;
        /// and 40 copies select 0-19 and 48-67. For three 32-CPU nodes (0-31, 32-63, 64-95),
        /// 3 copies select 0, 32, 64 and 40 copies select 0-13, 32-44, 64-76.
        /// The returned list contains individual CPU IDs, not range notation.
        /// </remarks>
        /// <param name="cancellationToken">A token used to cancel the topology query.</param>
        /// <returns>The selected CPU IDs in ascending order, separated by commas.</returns>
        private async Task<string> GetSymmetricNumaProcessorAffinityAsync(CancellationToken cancellationToken)
        {
            if (this.Platform != PlatformID.Unix ||
                (!string.Equals(this.SpecProfile, "intrate", StringComparison.OrdinalIgnoreCase) &&
                 !string.Equals(this.SpecProfile, "fprate", StringComparison.OrdinalIgnoreCase)))
            {
                throw new NotSupportedException("Symmetric NUMA processor affinity is supported only for Linux intrate and fprate runs.");
            }

            if (!string.IsNullOrWhiteSpace(this.NumaProcessorAffinity) &&
                !string.Equals(this.NumaProcessorAffinity, "symmetric", StringComparison.OrdinalIgnoreCase))
            {
                throw new ArgumentException("NumaProcessorAffinity and EnableNumaProcessorAffinitySymmetric cannot both be specified.", nameof(this.NumaProcessorAffinity));
            }

            if (this.CopyCount <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(this.CopyCount), this.CopyCount, "CopyCount must be greater than zero for symmetric NUMA processor affinity.");
            }

            IReadOnlyList<NumaNode> nodes;
            try
            {
                using (IProcessProxy process = this.systemManager.ProcessManager.CreateProcess("numactl", "--hardware", this.PackageDirectory))
                {
                    await process.StartAndWaitAsync(cancellationToken);
                    cancellationToken.ThrowIfCancellationRequested();

                    string topology = process.StandardOutput.ToString().Trim();
                    if (process.IsErrored() || !SpecCpuExecutor.TryParseNumaTopology(topology, Array.Empty<int>(), out nodes))
                    {
                        throw new DependencyException("Symmetric NUMA processor affinity requires a readable numactl --hardware topology.", ErrorReason.WorkloadDependencyMissing);
                    }
                }
            }
            catch (Win32Exception exc)
            {
                throw new DependencyException("Symmetric NUMA processor affinity requires numactl to be installed.", exc, ErrorReason.WorkloadDependencyMissing);
            }

            List<IReadOnlyList<int>> nodeCpus = nodes
                .Where(node => node.Cpus.Count > 0)
                .Select(node => (IReadOnlyList<int>)node.Cpus.OrderBy(cpu => cpu).ToList())
                .ToList();

            if (nodeCpus.Sum(cpus => cpus.Count) < this.CopyCount)
            {
                throw new ArgumentException($"CopyCount={this.CopyCount} exceeds the number of CPUs available across NUMA nodes.", nameof(this.CopyCount));
            }

            List<int> selectedCpus = new List<int>(this.CopyCount);
            for (int index = 0; selectedCpus.Count < this.CopyCount; index++)
            {
                foreach (IReadOnlyList<int> cpus in nodeCpus)
                {
                    if (index < cpus.Count)
                    {
                        selectedCpus.Add(cpus[index]);
                        if (selectedCpus.Count == this.CopyCount)
                        {
                            break;
                        }
                    }
                }
            }

            return string.Join(",", selectedCpus.OrderBy(cpu => cpu));
        }

        private async Task<string> WritePinnedSpecCpuConfigAsync(EventContext telemetryContext, CancellationToken cancellationToken)
        {
            this.LogSpecCpuStep(telemetryContext, "AffinityValidationStarted", ("requestedCpuIds", this.NumaProcessorAffinity));
            if (this.Platform != PlatformID.Unix ||
                (!string.Equals(this.SpecProfile, "intrate", StringComparison.OrdinalIgnoreCase) &&
                 !string.Equals(this.SpecProfile, "fprate", StringComparison.OrdinalIgnoreCase)))
            {
                throw new NotSupportedException("SPEC CPU per-copy processor affinity is supported only for Linux intrate and fprate runs.");
            }

            LinuxProcessAffinityConfiguration affinityConfig = (LinuxProcessAffinityConfiguration)ProcessAffinityConfiguration.Create(this.Platform, this.NumaProcessorAffinity);
            IReadOnlyList<int> cores = affinityConfig.Cores;
            if (cores.Count != this.CopyCount)
            {
                throw new ArgumentException($"NumaProcessorAffinity must specify exactly one distinct CPU per SPEC copy (CopyCount={this.CopyCount}, CPUs={cores.Count}).", nameof(this.NumaProcessorAffinity));
            }

            bool useCopyNumber = cores.Select((core, copy) => core == copy).All(matches => matches);
            string copyCpu = useCopyNumber ? "$SPECCOPYNUM" : "$BIND";
            this.LogSpecCpuStep(telemetryContext, "AffinityValidated", ("cpuIds", string.Join(",", cores)), ("mapping", copyCpu));

            this.LogSpecCpuStep(telemetryContext, "NumactlCheckStarted");
            try
            {
                using (IProcessProxy process = this.systemManager.ProcessManager.CreateProcess("numactl", "--version", this.PackageDirectory))
                {
                    await process.StartAndWaitAsync(cancellationToken);
                    if (!cancellationToken.IsCancellationRequested && process.IsErrored())
                    {
                        throw new DependencyException("SPEC CPU processor affinity requires a working numactl installation.", ErrorReason.WorkloadDependencyMissing);
                    }

                    this.LogSpecCpuStep(telemetryContext, "NumactlChecked", ("exitCode", process.ExitCode));
                }
            }
            catch (Win32Exception exc)
            {
                throw new DependencyException("SPEC CPU processor affinity requires numactl to be installed.", exc, ErrorReason.WorkloadDependencyMissing);
            }

            try
            {
                using (IProcessProxy process = this.systemManager.ProcessManager.CreateProcess("numactl", "--hardware", this.PackageDirectory))
                {
                    await process.StartAndWaitAsync(cancellationToken);
                    cancellationToken.ThrowIfCancellationRequested();

                    string topology = process.StandardOutput.ToString().Trim();
                    bool available = !process.IsErrored() && SpecCpuExecutor.TryParseNumaTopology(topology, cores, out _);

                    this.LogSpecCpuStep(
                        telemetryContext,
                        "NumactlTopology",
                        ("cpuIds", string.Join(",", cores)),
                        ("topology", topology),
                        ("available", available),
                        ("exitCode", process.ExitCode),
                        ("error", process.IsErrored() ? process.StandardError.ToString().Trim() : available ? string.Empty : "Unable to parse NUMA topology for the selected CPUs."));
                }
            }
            catch (Win32Exception exc)
            {
                this.LogSpecCpuStep(telemetryContext, "NumactlTopology", ("cpuIds", string.Join(",", cores)), ("available", false), ("error", exc.Message));
            }

            (string executable, string arguments) = affinityConfig.GetAffinityProcessInfo("true");
            this.LogSpecCpuStep(telemetryContext, "AffinityPreflightStarted", ("arguments", $"--localalloc {arguments}"));
            using (IProcessProxy process = this.systemManager.ProcessManager.CreateProcess(executable, $"--localalloc {arguments}", this.PackageDirectory))
            {
                await process.StartAndWaitAsync(cancellationToken);
                if (!cancellationToken.IsCancellationRequested && process.IsErrored())
                {
                    throw new ArgumentException($"NumaProcessorAffinity contains CPUs that cannot be bound with numactl --localalloc. {process.StandardError}", nameof(this.NumaProcessorAffinity));
                }

                this.LogSpecCpuStep(telemetryContext, "AffinityPreflightCompleted", ("exitCode", process.ExitCode));
            }

            string configurationFile = this.GetConfigurationFileName();
            string configurationPath = this.Combine(this.PackageDirectory, "config", configurationFile);
            string configText = await this.fileSystem.File.ReadAllTextAsync(configurationPath);
            const string rateSection = "intrate,fprate:";
            if (!configText.Contains(rateSection, StringComparison.OrdinalIgnoreCase))
            {
                throw new WorkloadException($"SPEC CPU configuration '{configurationPath}' is missing the '{rateSection}' section required for processor affinity.");
            }

            string bind = useCopyNumber ? string.Empty : $"   bind = {string.Join(",", cores)}\n";
            string submit = $"   submit = numactl --localalloc --physcpubind={copyCpu} -- $command";
            configText = configText.Replace(rateSection, $"{rateSection}\n{bind}{submit}", StringComparison.OrdinalIgnoreCase);

            string configId = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join(",", cores)))).Substring(0, 16);
            string pinnedConfigFile = $"{Path.GetFileNameWithoutExtension(configurationFile)}-affinity-{configId}.cfg";
            await this.fileSystem.File.WriteAllTextAsync(this.Combine(this.PackageDirectory, "config", pinnedConfigFile), configText, cancellationToken);
            this.LogSpecCpuStep(telemetryContext, "ConfigGenerated", ("configurationFile", pinnedConfigFile), ("cpuIds", string.Join(",", cores)), ("submit", submit));
            return pinnedConfigFile;
        }

        private static bool TryParseNumaTopology(string topology, IReadOnlyList<int> selectedCpus, out IReadOnlyList<NumaNode> parsedNodes)
        {
            parsedNodes = null;
            Match header = Regex.Match(topology, @"(?m)^available:[ \t]*(?<count>\d+)[ \t]+nodes\b");
            if (!header.Success || !int.TryParse(header.Groups["count"].Value, out int nodeCount) || nodeCount == 0)
            {
                return false;
            }

            Dictionary<int, NumaNode> nodes = new Dictionary<int, NumaNode>();
            MatchCollection entries = Regex.Matches(topology, @"(?m)^node[ \t]+(?<id>\d+)[ \t]+(?<field>cpus|size|free):[ \t]*(?<value>[^\r\n]*)");
            foreach (Match entry in entries)
            {
                if (!int.TryParse(entry.Groups["id"].Value, out int nodeId))
                {
                    return false;
                }

                if (!nodes.TryGetValue(nodeId, out NumaNode node))
                {
                    node = new NumaNode(nodeId);
                    nodes.Add(nodeId, node);
                }

                string field = entry.Groups["field"].Value;
                string value = entry.Groups["value"].Value.Trim();
                if (field == "cpus")
                {
                    if (node.Cpus != null)
                    {
                        return false;
                    }

                    List<int> cpus = new List<int>();
                    foreach (string cpu in value.Split((char[])null, StringSplitOptions.RemoveEmptyEntries))
                    {
                        if (!int.TryParse(cpu, out int cpuId) || cpuId < 0)
                        {
                            return false;
                        }

                        cpus.Add(cpuId);
                    }

                    node.Cpus = cpus;
                }
                else
                {
                    Match memory = Regex.Match(value, @"^(?<mb>\d+(?:\.\d+)?)[ \t]+MB$");
                    if (!memory.Success || !double.TryParse(memory.Groups["mb"].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double megabytes))
                    {
                        return false;
                    }

                    if (field == "size")
                    {
                        if (node.SizeMb.HasValue)
                        {
                            return false;
                        }

                        node.SizeMb = megabytes;
                    }
                    else
                    {
                        if (node.FreeMb.HasValue)
                        {
                            return false;
                        }

                        node.FreeMb = megabytes;
                    }
                }
            }

            if (nodes.Count != nodeCount || nodes.Values.Any(node => node.Cpus == null || !node.SizeMb.HasValue || !node.FreeMb.HasValue))
            {
                return false;
            }

            if (nodes.Values.SelectMany(node => node.Cpus).Distinct().Count() != nodes.Values.Sum(node => node.Cpus.Count)
                || selectedCpus.Any(cpu => nodes.Values.Count(node => node.Cpus.Contains(cpu)) != 1))
            {
                return false;
            }

            parsedNodes = nodes.Values.OrderBy(node => node.Id).ToList();
            return true;
        }

        private void LogSpecCpuStep(EventContext telemetryContext, string step, params (string Name, object Value)[] details)
        {
            EventContext stepContext = telemetryContext.Clone()
                .AddContext("scenario", this.Scenario ?? string.Empty)
                .AddContext("specProfile", this.SpecProfile ?? string.Empty)
                .AddContext("benchmarks", this.Benchmarks ?? string.Empty)
                .AddContext("copies", this.CopyCount)
                .AddContext("pinningEnabled", !string.IsNullOrWhiteSpace(this.NumaProcessorAffinity));

            foreach ((string name, object value) in details)
            {
                stepContext.AddContext(name, value);
            }

            this.Logger.LogMessage($"{this.TypeName}.{step}", LogLevel.Information, stepContext);
        }

        private void LogSpecCpuFailure(EventContext telemetryContext, string stage, Exception exception)
        {
            EventContext errorContext = telemetryContext.Clone()
                .AddContext("scenario", this.Scenario ?? string.Empty)
                .AddContext("specProfile", this.SpecProfile ?? string.Empty)
                .AddContext("stage", stage)
                .AddError(exception);

            this.Logger.LogMessage($"{this.TypeName}.Failed", LogLevel.Error, errorContext);
        }

        private async Task WriteSpecCpuConfigAsync(CancellationToken cancellationToken)
        {
            string configurationFile = this.GetConfigurationFileName();
            string templateText = await this.fileSystem.File.ReadAllTextAsync(
                this.PlatformSpecifics.GetScriptPath("speccpu", configurationFile));

            string runScript = this.Platform == PlatformID.Unix
                ? SpecCpuExecutor.SpecCpuRunShell
                : SpecCpuExecutor.SpecCpuRunBat;

            this.fileSystem.File.Copy(
                this.PlatformSpecifics.GetScriptPath("speccpu", runScript),
                this.Combine(this.PackageDirectory, runScript),
                true);

            templateText = await this.CustomizeConfigurationAsync(templateText, cancellationToken);
            templateText = templateText.Replace(
                SpecCpuConfigPlaceholder.BaseOptimizingFlags,
                this.BaseOptimizingFlags,
                StringComparison.OrdinalIgnoreCase);
            templateText = templateText.Replace(
                SpecCpuConfigPlaceholder.PeakOptimizingFlags,
                this.PeakOptimizingFlags,
                StringComparison.OrdinalIgnoreCase);
            templateText = templateText.Replace(
                SpecCpuConfigPlaceholder.Threads,
                this.ThreadCount.ToString(),
                StringComparison.OrdinalIgnoreCase);

            await this.fileSystem.File.WriteAllTextAsync(
                this.Combine(this.PackageDirectory, "config", configurationFile),
                templateText,
                cancellationToken);
        }

        internal class SpecCpuState : State
        {
            public SpecCpuState(IDictionary<string, IConvertible> properties = null)
                : base(properties)
            {
            }

            public bool SpecCpuInitialized
            {
                get
                {
                    return this.Properties.GetValue<bool>(nameof(SpecCpuState.SpecCpuInitialized), false);
                }

                set
                {
                    this.Properties[nameof(SpecCpuState.SpecCpuInitialized)] = value;
                }
            }
        }

        private sealed class NumaNode
        {
            public NumaNode(int id)
            {
                this.Id = id;
            }

            public int Id { get; }

            public List<int> Cpus { get; set; }

            public double? SizeMb { get; set; }

            public double? FreeMb { get; set; }
        }

        private static class SpecCpuConfigPlaceholder
        {
            public const string BaseOptimizingFlags = "$BaseOptimizingFlags$";
            public const string PeakOptimizingFlags = "$PeakOptimizingFlags$";
            public const string Threads = "$Threads$";
        }
    }
}
