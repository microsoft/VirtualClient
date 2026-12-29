// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

namespace VirtualClient.UnitTests
{
    using AutoFixture;
    using Microsoft.Extensions.Configuration;
    using Microsoft.Extensions.DependencyInjection;
    using Microsoft.Extensions.DependencyInjection.Extensions;
    using Microsoft.Extensions.Logging;
    using Moq;
    using NUnit.Framework;
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Runtime.InteropServices;
    using System.Security.Cryptography.X509Certificates;
    using System.Threading;
    using System.Threading.Tasks;
    using VirtualClient.Configuration;
    using VirtualClient.Contracts;
    using VirtualClient.Identity;
    using VirtualClient.TestExtensions;

    [TestFixture]
    [Platform("Win", Reason = "Path.GetFullPath() behavior cannot be readily supported when running Linux-like paths.")]
    [Category("Unit")]
    internal class CommandBaseTests : CommandBase
    {
        private MockFixture mockFixture;

        // Note:
        // Property and method overrides are defined at the bottom of this class below
        // the unit tests.

        public void SetupTest(PlatformID platform, Architecture architecture)
        {
            this.mockFixture = new MockFixture();
            this.mockFixture.Setup(platform, architecture);
            this.mockFixture.SetupCertificateMocks();

            this.ExperimentId = this.mockFixture.SystemManagement.Object.ExperimentId;
            this.LogDirectory = null;
            this.PackageDirectory = null;
            this.StateDirectory = null;
            this.TempDirectory = null;
        }

        [Test]
        [Order(0)]
        [TestCase(PlatformID.Unix, Architecture.X64)]
        [TestCase(PlatformID.Unix, Architecture.Arm64)]
        [TestCase(PlatformID.Win32NT, Architecture.X64)]
        [TestCase(PlatformID.Win32NT, Architecture.Arm64)]
        public void ApplicationUsesTheExpectedDefaultLogDirectoryLocation(PlatformID platform, Architecture architecture)
        {
            this.SetupTest(platform, architecture);

            string expectedDirectory = this.mockFixture.Combine(this.mockFixture.PlatformSpecifics.CurrentDirectory, "logs");
            string defaultDirectory = this.mockFixture.PlatformSpecifics.LogsDirectory;

            this.EvaluateDirectoryPathOverrides(this.mockFixture.PlatformSpecifics);
            string actualDirectory = this.mockFixture.PlatformSpecifics.LogsDirectory;

            Assert.AreEqual(expectedDirectory, defaultDirectory, "Default logs directory does not match expected.");
            Assert.AreEqual(expectedDirectory, actualDirectory);
        }

        [Test]
        [Order(1)]
        [TestCase(PlatformID.Unix, Architecture.X64)]
        [TestCase(PlatformID.Unix, Architecture.Arm64)]
        [TestCase(PlatformID.Win32NT, Architecture.X64)]
        [TestCase(PlatformID.Win32NT, Architecture.Arm64)]
        public void ApplicationUsesTheExpectedLogDirectoryLocationWhenSpecifiedOnTheCommandLine(PlatformID platform, Architecture architecture)
        {
            this.SetupTest(platform, architecture);

            // Setup:
            // Property set when --log-dir=<path> is used on the command line.
            string expectedDirectory = this.mockFixture.Combine(this.mockFixture.PlatformSpecifics.CurrentDirectory, "alternate_logs_1");
            this.LogDirectory = expectedDirectory;

            this.EvaluateDirectoryPathOverrides(this.mockFixture.PlatformSpecifics);
            string actualDirectory = this.mockFixture.PlatformSpecifics.LogsDirectory;

            Assert.AreEqual(expectedDirectory, actualDirectory);
        }

        [Test]
        [Order(2)]
        [TestCase(PlatformID.Unix, Architecture.X64)]
        [TestCase(PlatformID.Unix, Architecture.Arm64)]
        [TestCase(PlatformID.Win32NT, Architecture.X64)]
        [TestCase(PlatformID.Win32NT, Architecture.Arm64)]
        public void ApplicationUsesTheExpectedLogDirectoryLocationWhenSpecifiedInTheSupportedEnvironmentVariable(PlatformID platform, Architecture architecture)
        {
            this.SetupTest(platform, architecture);

            // Setup:
            // Environment variable 'VC_LOGS_DIR' can be used to define the logs directory.
            string expectedDirectory = this.mockFixture.Combine(this.mockFixture.PlatformSpecifics.CurrentDirectory, "alternate_logs_2");
            this.mockFixture.SetEnvironmentVariable(EnvironmentVariable.VC_LOGS_DIR, expectedDirectory);

            this.EvaluateDirectoryPathOverrides(this.mockFixture.PlatformSpecifics);
            string actualDirectory = this.mockFixture.PlatformSpecifics.LogsDirectory;

            Assert.AreEqual(expectedDirectory, actualDirectory);
        }

        [Test]
        [Order(20)]
        [TestCase(PlatformID.Unix, Architecture.X64)]
        [TestCase(PlatformID.Unix, Architecture.Arm64)]
        [TestCase(PlatformID.Win32NT, Architecture.X64)]
        [TestCase(PlatformID.Win32NT, Architecture.Arm64)]
        public void ApplicationUsesTheExpectedLogDirectoryLocationWhenIsolationRequested(PlatformID platform, Architecture architecture)
        {
            this.SetupTest(platform, architecture);

            // Scenario:
            // --isolated or --isolated=logs defined on the command line.
            string experimentId = Guid.NewGuid().ToString();
            string logDirectory = this.mockFixture.Combine(this.mockFixture.PlatformSpecifics.CurrentDirectory, "logs");
            this.ExperimentId = experimentId;
            this.LogDirectory = logDirectory;
            this.IsolationTargets = new List<string> { "logs" };

            this.EvaluateDirectoryPathOverrides(this.mockFixture.PlatformSpecifics);
            string expectedDirectory = this.mockFixture.Combine(logDirectory, experimentId);
            string actualDirectory = this.mockFixture.PlatformSpecifics.LogsDirectory;

            Assert.AreEqual(expectedDirectory, actualDirectory);
        }

        [Test]
        [Order(3)]
        [TestCase(PlatformID.Unix, Architecture.X64)]
        [TestCase(PlatformID.Unix, Architecture.Arm64)]
        [TestCase(PlatformID.Win32NT, Architecture.X64)]
        [TestCase(PlatformID.Win32NT, Architecture.Arm64)]
        public void ApplicationUsesTheExpectedDefaultPackagesDirectoryLocation(PlatformID platform, Architecture architecture)
        {
            this.SetupTest(platform, architecture);

            string expectedDirectory = this.mockFixture.Combine(this.mockFixture.PlatformSpecifics.CurrentDirectory, "packages");
            string defaultDirectory = this.mockFixture.PlatformSpecifics.PackagesDirectory;

            this.EvaluateDirectoryPathOverrides(this.mockFixture.PlatformSpecifics);
            string actualDirectory = this.mockFixture.PlatformSpecifics.PackagesDirectory;

            Assert.AreEqual(expectedDirectory, defaultDirectory, "Default packages directory does not match expected.");
            Assert.AreEqual(expectedDirectory, actualDirectory);
        }

        [Test]
        [Order(4)]
        [TestCase(PlatformID.Unix, Architecture.X64)]
        [TestCase(PlatformID.Unix, Architecture.Arm64)]
        [TestCase(PlatformID.Win32NT, Architecture.X64)]
        [TestCase(PlatformID.Win32NT, Architecture.Arm64)]
        public void ApplicationUsesTheExpectedPackagesDirectoryLocationWhenSpecifiedOnTheCommandLine(PlatformID platform, Architecture architecture)
        {
            this.SetupTest(platform, architecture);

            // Setup:
            // Property set when --package-dir=<path> is used on the command line.
            string expectedDirectory = this.mockFixture.Combine(this.mockFixture.PlatformSpecifics.CurrentDirectory, "alternate_packages_1");
            this.PackageDirectory = expectedDirectory;

            this.EvaluateDirectoryPathOverrides(this.mockFixture.PlatformSpecifics);
            string actualDirectory = this.mockFixture.PlatformSpecifics.PackagesDirectory;

            Assert.AreEqual(expectedDirectory, actualDirectory);
        }

        [Test]
        [Order(5)]
        [TestCase(PlatformID.Unix, Architecture.X64)]
        [TestCase(PlatformID.Unix, Architecture.Arm64)]
        [TestCase(PlatformID.Win32NT, Architecture.X64)]
        [TestCase(PlatformID.Win32NT, Architecture.Arm64)]
        public void ApplicationUsesTheExpectedPackagesDirectoryLocationWhenSpecifiedInTheSupportedEnvironmentVariable(PlatformID platform, Architecture architecture)
        {
            this.SetupTest(platform, architecture);

            // Setup:
            // Environment variable 'VC_PACKAGES_DIR' can be used to define the logs directory.
            string expectedDirectory = this.mockFixture.Combine(this.mockFixture.PlatformSpecifics.CurrentDirectory, "alternate_packages_2");
            this.mockFixture.SetEnvironmentVariable(EnvironmentVariable.VC_PACKAGES_DIR, expectedDirectory);

            this.EvaluateDirectoryPathOverrides(this.mockFixture.PlatformSpecifics);
            string actualDirectory = this.mockFixture.PlatformSpecifics.PackagesDirectory;

            Assert.AreEqual(expectedDirectory, actualDirectory);
        }

        [Test]
        [Order(21)]
        [TestCase(PlatformID.Unix, Architecture.X64)]
        [TestCase(PlatformID.Unix, Architecture.Arm64)]
        [TestCase(PlatformID.Win32NT, Architecture.X64)]
        [TestCase(PlatformID.Win32NT, Architecture.Arm64)]
        public void ApplicationUsesTheExpectedPackagesDirectoryLocationWhenIsolationRequested(PlatformID platform, Architecture architecture)
        {
            this.SetupTest(platform, architecture);

            // Scenario:
            // --isolated or --isolated=packages defined on the command line.
            string experimentId = Guid.NewGuid().ToString();
            string packageDirectory = this.mockFixture.Combine(this.mockFixture.PlatformSpecifics.CurrentDirectory, "packages");
            this.ExperimentId = experimentId;
            this.PackageDirectory = packageDirectory;
            this.IsolationTargets = new List<string> { "packages" };

            this.EvaluateDirectoryPathOverrides(this.mockFixture.PlatformSpecifics);
            string expectedDirectory = this.mockFixture.Combine(packageDirectory, experimentId);
            string actualDirectory = this.mockFixture.PlatformSpecifics.PackagesDirectory;
            Assert.AreEqual(expectedDirectory, actualDirectory);
        }

        [Test]
        [Order(6)]
        [TestCase(PlatformID.Unix, Architecture.X64)]
        [TestCase(PlatformID.Unix, Architecture.Arm64)]
        [TestCase(PlatformID.Win32NT, Architecture.X64)]
        [TestCase(PlatformID.Win32NT, Architecture.Arm64)]
        public void ApplicationUsesTheExpectedDefaultStateDirectoryLocation(PlatformID platform, Architecture architecture)
        {
            this.SetupTest(platform, architecture);

            PlatformSpecifics platformSpecifics = new PlatformSpecifics(platform, architecture);
            string expectedDirectory = this.mockFixture.Combine(MockFixture.GetDirectory(typeof(CommandBaseTests), "state"));
            string defaultDirectory = platformSpecifics.StateDirectory;

            this.EvaluateDirectoryPathOverrides(platformSpecifics);
            string actualDirectory = platformSpecifics.StateDirectory;

            Assert.AreEqual(expectedDirectory, defaultDirectory, "Default state directory does not match expected.");
            Assert.AreEqual(expectedDirectory, actualDirectory);
        }

        [Test]
        [Order(7)]
        [TestCase(PlatformID.Unix, Architecture.X64)]
        [TestCase(PlatformID.Unix, Architecture.Arm64)]
        [TestCase(PlatformID.Win32NT, Architecture.X64)]
        [TestCase(PlatformID.Win32NT, Architecture.Arm64)]
        public void ApplicationUsesTheExpectedStateDirectoryLocationWhenSpecifiedOnTheCommandLine(PlatformID platform, Architecture architecture)
        {
            this.SetupTest(platform, architecture);

            // Setup:
            // Property set when --state-dir=<path> is used on the command line.
            string expectedDirectory = this.mockFixture.Combine(this.mockFixture.PlatformSpecifics.CurrentDirectory, "alternate_state_1");
            this.StateDirectory = expectedDirectory;

            this.EvaluateDirectoryPathOverrides(this.mockFixture.PlatformSpecifics);
            string actualDirectory = this.mockFixture.PlatformSpecifics.StateDirectory;

            Assert.AreEqual(expectedDirectory, actualDirectory);
        }

        [Test]
        [Order(8)]
        [TestCase(PlatformID.Unix, Architecture.X64)]
        [TestCase(PlatformID.Unix, Architecture.Arm64)]
        [TestCase(PlatformID.Win32NT, Architecture.X64)]
        [TestCase(PlatformID.Win32NT, Architecture.Arm64)]
        public void ApplicationUsesTheExpectedStateDirectoryLocationWhenSpecifiedInTheSupportedEnvironmentVariable(PlatformID platform, Architecture architecture)
        {
            this.SetupTest(platform, architecture);

            // Setup:
            // Environment variable 'VC_STATE_DIR' can be used to define the logs directory.
            string expectedDirectory = this.mockFixture.Combine(this.mockFixture.PlatformSpecifics.CurrentDirectory, "alternate_state_2");
            this.mockFixture.SetEnvironmentVariable(EnvironmentVariable.VC_STATE_DIR, expectedDirectory);

            this.EvaluateDirectoryPathOverrides(this.mockFixture.PlatformSpecifics);
            string actualDirectory = this.mockFixture.PlatformSpecifics.StateDirectory;

            Assert.AreEqual(expectedDirectory, actualDirectory);
        }

        [Test]
        [Order(22)]
        [TestCase(PlatformID.Unix, Architecture.X64)]
        [TestCase(PlatformID.Unix, Architecture.Arm64)]
        [TestCase(PlatformID.Win32NT, Architecture.X64)]
        [TestCase(PlatformID.Win32NT, Architecture.Arm64)]
        public void ApplicationUsesTheExpectedStateDirectoryLocationWhenIsolationRequested(PlatformID platform, Architecture architecture)
        {
            this.SetupTest(platform, architecture);

            // Scenario:
            // --isolated or --isolated=state defined on the command line.
            string experimentId = Guid.NewGuid().ToString();
            string stateDirectory = this.mockFixture.Combine(this.mockFixture.PlatformSpecifics.CurrentDirectory, "state");
            this.ExperimentId = experimentId;
            this.StateDirectory = stateDirectory;
            this.IsolationTargets = new List<string> { "state" };

            this.EvaluateDirectoryPathOverrides(this.mockFixture.PlatformSpecifics);
            string expectedDirectory = this.mockFixture.Combine(stateDirectory, experimentId);
            string actualDirectory = this.mockFixture.PlatformSpecifics.StateDirectory;

            Assert.AreEqual(expectedDirectory, actualDirectory);
        }

        [Test]
        [Order(23)]
        public void ApplicationEnsuresContainmentOfTheStateDirectoryForSecurityOnUnixPlatforms()
        {
            this.SetupTest(PlatformID.Unix, Architecture.X64);

            List<string> unsupportedDirectories = new List<string>
            {
                "/home/user/state_dir_not_contained",
                "/etc/any_app",
                "/etc/docker",
                "/etc/kubernetes",
                "/etc/passwd",
                "/run/any_app",
                "/var/cache/any_app",
                "/var/lib"
            };

            PlatformSpecifics platformSpecifics = new PlatformSpecifics(PlatformID.Unix, Architecture.X64, "/home/user/virtualclient", true);
            foreach (string directory in unsupportedDirectories)
            {
                platformSpecifics.StateDirectory = directory;

                NotSupportedException exception = Assert.Throws<NotSupportedException>(() => this.ValidatePathContainment(platformSpecifics));
                Assert.IsTrue(exception.Message.Contains(
                    "For security/containment the state directory cannot be outside of the Virtual Client root directory.",
                    StringComparison.Ordinal),
                    $"Offending Path: {directory}");
            }
        }

        [Test]
        [Order(24)]
        public void ApplicationEnsuresContainmentOfTheStateDirectoryForSecurityOnWindowsPlatforms()
        {
            this.SetupTest(PlatformID.Win32NT, Architecture.X64);

            List<string> unsupportedDirectories = new List<string>
            {
                "C:\\Users\\User\\state_dir_not_contained",
                "C:\\Users\\User\\.docker",
                "C:\\Users\\User\\.vscode",
                "C:\\Users\\User\\AppData\\Local",
                "C:\\ProgramData\\Any_App",
                "C:\\ProgramData\\Docker\\config",
                "C:\\ProgramData\\containerd",
                "C:\\Program Files\\Any_App",
                "C:\\Program Files (x86)\\Any_App",
                "C:\\actions-runner\\_work\\"
            };

            PlatformSpecifics platformSpecifics = new PlatformSpecifics(PlatformID.Win32NT, Architecture.X64, "C:\\Users\\User\\virtualclient", false);
            foreach (string directory in unsupportedDirectories)
            {
                platformSpecifics.StateDirectory = directory;

                NotSupportedException exception = Assert.Throws<NotSupportedException>(() => this.ValidatePathContainment(platformSpecifics));
                Assert.IsTrue(exception.Message.Contains(
                    "For security/containment the state directory cannot be outside of the Virtual Client root directory.",
                    StringComparison.Ordinal),
                    $"Offending Path: {directory}");
            }
        }

        [Test]
        [Order(9)]
        [TestCase(PlatformID.Unix, Architecture.X64)]
        [TestCase(PlatformID.Unix, Architecture.Arm64)]
        [TestCase(PlatformID.Win32NT, Architecture.X64)]
        [TestCase(PlatformID.Win32NT, Architecture.Arm64)]
        public void ApplicationUsesTheExpectedDefaultTempDirectoryLocation(PlatformID platform, Architecture architecture)
        {
            this.SetupTest(platform, architecture);

            PlatformSpecifics platformSpecifics = new PlatformSpecifics(platform, architecture);
            string expectedDirectory = this.mockFixture.Combine(MockFixture.GetDirectory(typeof(CommandBaseTests), "temp"));
            string defaultDirectory = platformSpecifics.TempDirectory;

            this.EvaluateDirectoryPathOverrides(platformSpecifics);
            string actualDirectory = platformSpecifics.TempDirectory;

            Assert.AreEqual(expectedDirectory, defaultDirectory, "Default temp directory does not match expected.");
            Assert.AreEqual(expectedDirectory, actualDirectory);
        }

        [Test]
        [Order(10)]
        [TestCase(PlatformID.Unix, Architecture.X64)]
        [TestCase(PlatformID.Unix, Architecture.Arm64)]
        [TestCase(PlatformID.Win32NT, Architecture.X64)]
        [TestCase(PlatformID.Win32NT, Architecture.Arm64)]
        public void ApplicationUsesTheExpectedTempDirectoryLocationWhenSpecifiedOnTheCommandLine(PlatformID platform, Architecture architecture)
        {
            this.SetupTest(platform, architecture);

            // Setup:
            // Property set when --temp-dir=<path> is used on the command line.
            string expectedDirectory = this.mockFixture.Combine(this.mockFixture.PlatformSpecifics.CurrentDirectory, "alternate_temp_1");
            this.TempDirectory = expectedDirectory;

            this.EvaluateDirectoryPathOverrides(this.mockFixture.PlatformSpecifics);
            string actualDirectory = this.mockFixture.PlatformSpecifics.TempDirectory;

            Assert.AreEqual(expectedDirectory, actualDirectory);
        }

        [Test]
        [Order(11)]
        [TestCase(PlatformID.Unix, Architecture.X64)]
        [TestCase(PlatformID.Unix, Architecture.Arm64)]
        [TestCase(PlatformID.Win32NT, Architecture.X64)]
        [TestCase(PlatformID.Win32NT, Architecture.Arm64)]
        public void ApplicationUsesTheExpectedTempDirectoryLocationWhenSpecifiedInTheSupportedEnvironmentVariable(PlatformID platform, Architecture architecture)
        {
            this.SetupTest(platform, architecture);

            // Setup:
            // Environment variable 'VC_TEMP_DIR' can be used to define the logs directory.
            string expectedDirectory = this.mockFixture.Combine(this.mockFixture.PlatformSpecifics.CurrentDirectory, "alternate_temp_2");
            this.mockFixture.SetEnvironmentVariable(EnvironmentVariable.VC_TEMP_DIR, expectedDirectory);

            this.EvaluateDirectoryPathOverrides(this.mockFixture.PlatformSpecifics);
            string actualDirectory = this.mockFixture.PlatformSpecifics.TempDirectory;

            Assert.AreEqual(expectedDirectory, actualDirectory);
        }

        [Test]
        [Order(22)]
        [TestCase(PlatformID.Unix, Architecture.X64)]
        [TestCase(PlatformID.Unix, Architecture.Arm64)]
        [TestCase(PlatformID.Win32NT, Architecture.X64)]
        [TestCase(PlatformID.Win32NT, Architecture.Arm64)]
        public void ApplicationUsesTheExpectedTempDirectoryLocationWhenIsolationRequested(PlatformID platform, Architecture architecture)
        {
            this.SetupTest(platform, architecture);

            // Scenario:
            // --isolated or --isolated=temp defined on the command line.
            string experimentId = Guid.NewGuid().ToString();
            string tempDirectory = this.mockFixture.Combine(this.mockFixture.PlatformSpecifics.CurrentDirectory, "temp");
            this.ExperimentId = experimentId;
            this.TempDirectory = tempDirectory;
            this.IsolationTargets = new List<string> { "temp" };

            this.EvaluateDirectoryPathOverrides(this.mockFixture.PlatformSpecifics);
            string expectedDirectory = this.mockFixture.Combine(tempDirectory, experimentId);
            string actualDirectory = this.mockFixture.PlatformSpecifics.TempDirectory;
            Assert.AreEqual(expectedDirectory, actualDirectory);
        }

        [Test]
        [Order(22)]
        [TestCase(PlatformID.Unix, Architecture.X64)]
        [TestCase(PlatformID.Unix, Architecture.Arm64)]
        [TestCase(PlatformID.Win32NT, Architecture.X64)]
        [TestCase(PlatformID.Win32NT, Architecture.Arm64)]
        public void ApplicationSetsExpectedEnvironmentVariablesForSdkIntegration(PlatformID platform, Architecture architecture)
        {
            // Scenario:
            // The following environment variables are set at the process-level so that any child processes spawned by the Virtual Client
            // will inherit these values. This is important for SDK script-based extensions integrations (e.g. passing the experiment ID to a script).
            this.SetupTest(platform, architecture);

            IDictionary<string, IConvertible> expectedMetadata = new Dictionary<string, IConvertible>
            {
                { "key1", "value1" },
                { "key2", "value2" }
            };

            IDictionary<string, IConvertible> expectedParameters = new Dictionary<string, IConvertible>
            {
                { "param1", "value1" },
                { "param2", "value2" }
            };

            this.Metadata = expectedMetadata;
            this.Parameters = expectedParameters;

            this.SetEnvironmentVariables(this.mockFixture.PlatformSpecifics);

            string expectedClientId = this.mockFixture.SystemManagement.Object.AgentId;
            string expectedExperimentId = this.mockFixture.SystemManagement.Object.ExperimentId;

            Assert.AreEqual(
                expectedClientId, 
                this.mockFixture.PlatformSpecifics.GetEnvironmentVariable(EnvironmentVariable.SDK_CLIENT_ID));

            Assert.AreEqual(
                expectedExperimentId, 
                this.mockFixture.PlatformSpecifics.GetEnvironmentVariable(EnvironmentVariable.SDK_EXPERIMENT_ID));

            Assert.AreEqual(
                string.Join(";", expectedMetadata.Select(kv => $"{kv.Key}={kv.Value}")),
                this.mockFixture.PlatformSpecifics.GetEnvironmentVariable(EnvironmentVariable.SDK_METADATA));

            Assert.AreEqual(
                string.Join(";", expectedParameters.Select(kv => $"{kv.Key}={kv.Value}")),
                this.mockFixture.PlatformSpecifics.GetEnvironmentVariable(EnvironmentVariable.SDK_PARAMETERS));
        }

        [Test]
        [Order(15)]
        [TestCase(PlatformID.Unix, Architecture.X64)]
        [TestCase(PlatformID.Unix, Architecture.Arm64)]
        [TestCase(PlatformID.Win32NT, Architecture.X64)]
        [TestCase(PlatformID.Win32NT, Architecture.Arm64)]
        public void CommandBaseCanCreateLoggers(PlatformID platform, Architecture architecture)
        {
            this.SetupTest(platform, architecture);

            TestCommandBase testCommand = new TestCommandBase();
            List<string> loggerDefinitions = new List<string>();
            testCommand.Loggers = loggerDefinitions;

            IList<ILoggerProvider> loggers = testCommand.CreateLogger(this.mockFixture.Dependencies);

            // 1 console
            Assert.AreEqual(loggers.Count, 1);
        }

        [Test]
        [Order(16)]
        public void CommandBaseCanCreateEventHubLoggers()
        {
            this.SetupTest(PlatformID.Unix, Architecture.X64);

            TestCommandBase testCommand = new TestCommandBase(this.mockFixture.CertificateManager.Object);
            this.mockFixture.CertificateManager.Setup(mgr => mgr.GetCertificateFromStoreAsync(It.IsAny<string>(), It.IsAny<IEnumerable<StoreLocation>>(), It.IsAny<StoreName>()))
                .ReturnsAsync(this.mockFixture.Create<X509Certificate2>());

            List<string> loggerDefinitions = new List<string>();
            loggerDefinitions.Add("eventHub;sb://any.servicebus.windows.net/?cid=307591a4-abb2-4559-af59-b47177d140cf&tid=985bbc17-e3a5-4fec-b0cb-40dbb8bc5959&crtt=123456789");
            testCommand.Loggers = loggerDefinitions;

            var inMemorySettings = new Dictionary<string, string>
            {
                { "EventHubLogSettings:IsEnabled", "true" },
                { "EventHubLogSettings:EventsHubName", "Events" },
                { "EventHubLogSettings:CountersHubName", "Counters" },
                { "EventHubLogSettings:MetricsHubName", "Metrics" },
                { "EventHubLogSettings:TracesHubName", "Traces" },
            };

            IConfiguration configuration = new ConfigurationBuilder()
                .AddInMemoryCollection(inMemorySettings)
                .Build();

            var eventHubLogSettings = new EventHubLogSettings();
            configuration.GetSection("EventHubLogSettings").Bind(eventHubLogSettings);

            this.mockFixture.Dependencies.RemoveAll<IConfiguration>();
            this.mockFixture.Dependencies.AddSingleton(configuration);

            IList<ILoggerProvider> loggers = testCommand.CreateLogger(this.mockFixture.Dependencies);

            // 1 console, 3 eventhub
            Assert.AreEqual(loggers.Count, 4);
        }

        [Test]
        [Order(17)]
        public void CommandBaseCanCreateMultipleLoggers()
        {
            this.SetupTest(PlatformID.Unix, Architecture.X64);

            TestCommandBase testCommand = new TestCommandBase(this.mockFixture.CertificateManager.Object);
            this.mockFixture.CertificateManager.Setup(mgr => mgr.GetCertificateFromStoreAsync(It.IsAny<string>(), It.IsAny<IEnumerable<StoreLocation>>(), It.IsAny<StoreName>()))
                .ReturnsAsync(this.mockFixture.Create<X509Certificate2>());

            List<string> loggerDefinitions = new List<string>();
            loggerDefinitions.Add("eventHub;sb://any.servicebus.windows.net/?cid=307591a4-abb2-4559-af59-b47177d140cf&tid=985bbc17-e3a5-4fec-b0cb-40dbb8bc5959&crtt=123456789");
            loggerDefinitions.Add("console");
            loggerDefinitions.Add("csv");
            loggerDefinitions.Add("file");
            testCommand.Loggers = loggerDefinitions;

            var inMemorySettings = new Dictionary<string, string>
            {
                { "EventHubLogSettings:IsEnabled", "true" },
                { "EventHubLogSettings:EventsHubName", "Events" },
                { "EventHubLogSettings:CountersHubName", "Counters" },
                { "EventHubLogSettings:MetricsHubName", "Metrics" },
                { "EventHubLogSettings:TracesHubName", "Traces" },
            };

            IConfiguration configuration = new ConfigurationBuilder()
                .AddInMemoryCollection(inMemorySettings)
                .Build();

            var eventHubLogSettings = new EventHubLogSettings();
            configuration.GetSection("EventHubLogSettings").Bind(eventHubLogSettings);

            this.mockFixture.Dependencies.RemoveAll<IConfiguration>();
            this.mockFixture.Dependencies.AddSingleton(configuration);

            IList<ILoggerProvider> loggers = testCommand.CreateLogger(this.mockFixture.Dependencies);

            // 1 console, 3 serilog and 1 csv file logger, 3 eventhub
            Assert.AreEqual(loggers.Count, 8);
        }

        /// <summary>
        /// Not implemented yet.
        /// </summary>
        protected override Task<int> ExecuteAsync(string[] args, IServiceCollection dependencies, CancellationTokenSource cancellationTokenSource)
        {
            throw new NotImplementedException();
        }

        public new void EvaluateDirectoryPathOverrides(PlatformSpecifics platformSpecifics)
        {
            base.EvaluateDirectoryPathOverrides(platformSpecifics);
        }

        private class TestCommandBase : CommandBase
        {
            public TestCommandBase(ICertificateManager certManager = null)
                : base()
            {
                this.CertificateManager = certManager;
            }

            public IList<ILoggerProvider> CreateLogger(IServiceCollection dependencies)
            {
                return base.InitializeLoggerProviders(dependencies, null);
            }

            public new void ValidatePathContainment(PlatformSpecifics platformSpecifics)
            {
                base.ValidatePathContainment(platformSpecifics);
            }

            protected override Task<int> ExecuteAsync(string[] args, IServiceCollection dependencies, CancellationTokenSource cancellationTokenSource)
            {
                throw new NotImplementedException();
            }
        }
    }
}
