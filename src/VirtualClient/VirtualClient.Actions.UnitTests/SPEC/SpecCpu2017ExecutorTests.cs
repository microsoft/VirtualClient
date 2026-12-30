// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

namespace VirtualClient.Actions
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.IO;
    using System.IO.Abstractions;
    using System.Linq;
    using System.Reflection;
    using System.Runtime.InteropServices;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using global::VirtualClient;
    using global::VirtualClient.Common.Contracts;
    using global::VirtualClient.Common.Telemetry;
    using global::VirtualClient.Contracts;
    using Microsoft.Extensions.DependencyInjection;
    using Moq;
    using Newtonsoft.Json.Linq;
    using NUnit.Framework;
    using VirtualClient.Common;
    using VirtualClient.Common.ProcessAffinity;

    [TestFixture]
    [Category("Unit")]
    public class SpecCpu2017ExecutorTests
    {
        private MockFixture mockFixture;
        private DependencyPath mockPackage;

        [Test]
        public void SpecCpuStateIsSerializeable()
        {
            State state = new State(new Dictionary<string, IConvertible>
            {
                ["SpecCpuInitialized"] = true
            });

            string serializedState = state.ToJson();
            JObject deserializedState = JObject.Parse(serializedState);

            SpecCpuExecutor.SpecCpuState result = deserializedState?.ToObject<SpecCpuExecutor.SpecCpuState>();
            Assert.AreEqual(true, result.SpecCpuInitialized);
        }

        [TestCase(null, "CPU2017.*")]
        [TestCase("csv", "CPU2017.*.csv")]
        [TestCase("txt", "CPU2017.*.txt")]
        public void SpecCpu2017ExecutorUsesVersionSpecificResultFilePatterns(string extension, string expectedPattern)
        {
            this.SetupLinux();

            using (TestSpecCpu2017Executor executor = new TestSpecCpu2017Executor(this.mockFixture.Dependencies, this.mockFixture.Parameters))
            {
                Assert.AreEqual(expectedPattern, executor.GetResultsFileSearchPattern(extension));
            }
        }

        [Test]
        public void SpecCpu2017ExecutorScopesInstallationStateByPackageAndVersion()
        {
            this.SetupLinux();
            this.mockFixture.Parameters[nameof(SpecCpuExecutor.PackageName)] = "SPECCPU2017-Custom";

            using (TestSpecCpu2017Executor executor = new TestSpecCpu2017Executor(this.mockFixture.Dependencies, this.mockFixture.Parameters))
            {
                Assert.AreEqual("SpecCpuState-2017-speccpu2017-custom", executor.GetInstallationStateId());
            }
        }

        [Test]
        public async Task SpecCpu2017ExecutorExecutesTheCorrectCommandsWithInstallationInLinux()
        {
            this.SetupLinux();
            ProcessStartInfo expectedInfo = new ProcessStartInfo();

            int coreCount = Environment.ProcessorCount;
            List<string> expectedCommands = new List<string>
            {
                $"sudo mount -t iso9660 -o ro,exec,loop {this.mockPackage.Path}/speccpu.iso {this.mockFixture.GetPackagePath()}/speccpu_mount",
                $"sudo ./install.sh -f -d {this.mockPackage.Path}",
                $"sudo gcc -dumpversion",
                $"sudo chmod -R ugo=rwx {this.mockPackage.Path}",
                $"sudo umount {this.mockFixture.GetPackagePath()}/speccpu_mount",
                $"bash runspeccpu.sh \"--config vc-linux-x64-2017.cfg --iterations 2 --copies 4 --threads 8 --tune all --reportable intrate\""
            };

            int processCount = 0;
            this.mockFixture.ProcessManager.OnCreateProcess = (exe, arguments, workingDir) =>
            {
                Assert.AreEqual(expectedCommands.ElementAt(processCount), $"{exe} {arguments}");
                processCount++;

                if (exe == "sudo" && arguments == "gcc -dumpversion")
                {
                    return new InMemoryProcess
                    {
                        StartInfo = new ProcessStartInfo
                        {
                            FileName = exe,
                            Arguments = arguments
                        },
                        StandardOutput = new ConcurrentBuffer(new StringBuilder("10")),
                        ExitCode = 0,
                        OnStart = () => true,
                        OnHasExited = () => true
                    };
                }
                else
                {
                    return new InMemoryProcess
                    {
                        StartInfo = new ProcessStartInfo
                        {
                            FileName = exe,
                            Arguments = arguments
                        },
                        ExitCode = 0,
                        OnStart = () => true,
                        OnHasExited = () => true
                    };
                }
            };

            using (TestSpecCpu2017Executor specCpuExecutor = new TestSpecCpu2017Executor(this.mockFixture.Dependencies, this.mockFixture.Parameters))
            {
                await specCpuExecutor.ExecuteAsync(CancellationToken.None).ConfigureAwait(false);
            }

            Assert.AreEqual(expectedCommands.Count, processCount);
        }

        [Test]
        public async Task SpecCpuExecutorRoutesAndExecutesThe2017Workload()
        {
            this.SetupLinux();
            this.mockFixture.Parameters[nameof(SpecCpuExecutor.PackageName)] = "speccpu2017";

            List<string> expectedCommands = new List<string>
            {
                $"sudo mount -t iso9660 -o ro,exec,loop {this.mockPackage.Path}/speccpu.iso {this.mockFixture.GetPackagePath()}/speccpu_mount",
                $"sudo ./install.sh -f -d {this.mockPackage.Path}",
                $"sudo gcc -dumpversion",
                $"sudo chmod -R ugo=rwx {this.mockPackage.Path}",
                $"sudo umount {this.mockFixture.GetPackagePath()}/speccpu_mount",
                $"bash runspeccpu.sh \"--config vc-linux-x64-2017.cfg --iterations 2 --copies 4 --threads 8 --tune all --reportable intrate\""
            };

            int processCount = 0;
            this.mockFixture.ProcessManager.OnCreateProcess = (exe, arguments, workingDir) =>
            {
                Assert.AreEqual(expectedCommands.ElementAt(processCount), $"{exe} {arguments}");
                processCount++;

                return new InMemoryProcess
                {
                    StartInfo = new ProcessStartInfo
                    {
                        FileName = exe,
                        Arguments = arguments
                    },
                    StandardOutput = exe == "sudo" && arguments == "gcc -dumpversion"
                        ? new ConcurrentBuffer(new StringBuilder("10"))
                        : new ConcurrentBuffer(),
                    ExitCode = 0,
                    OnStart = () => true,
                    OnHasExited = () => true
                };
            };

            using (TestSpecCpuExecutor specCpuExecutor = new TestSpecCpuExecutor(this.mockFixture.Dependencies, this.mockFixture.Parameters))
            {
                await specCpuExecutor.ExecuteAsync(EventContext.None, CancellationToken.None).ConfigureAwait(false);
            }

            Assert.AreEqual(expectedCommands.Count, processCount);
        }

        [Test]
        public async Task SpecCpu2017ExecutorExecutesTheCorrectCommandsWithInstallationInWindows()
        {
            this.SetupWindows();
            ProcessStartInfo expectedInfo = new ProcessStartInfo();

            int coreCount = Environment.ProcessorCount;
            List<string> expectedCommands = new List<string>
            {
                $"powershell -Command \"Mount-DiskImage -ImagePath {this.mockPackage.Path}\\speccpu.iso\"",
                $"powershell -Command \"(Get-DiskImage -ImagePath {this.mockPackage.Path}\\speccpu.iso| Get-Volume).DriveLetter\"",
                $"cmd /c echo 1 | X:\\install.bat {this.mockPackage.Path}",
                $"powershell -Command \"Dismount-DiskImage -ImagePath {this.mockPackage.Path}\\speccpu.iso\"",
                $"cmd /c runspeccpu.bat --config vc-win-x64-2017.cfg --iterations 2 --copies 4 --threads 8 --tune all --noreportable intrate"
            };

            int processCount = 0;
            this.mockFixture.ProcessManager.OnCreateProcess = (exe, arguments, workingDir) =>
            {
                Assert.AreEqual(expectedCommands.ElementAt(processCount), $"{exe} {arguments}");
                processCount++;
                ConcurrentBuffer output = new ConcurrentBuffer();
                if (arguments.Contains("Get-DiskImage"))
                {
                    output.Append("X");
                }

                return new InMemoryProcess
                {
                    StartInfo = new ProcessStartInfo
                    {
                        FileName = exe,
                        Arguments = arguments
                    },
                    ExitCode = 0,
                    OnStart = () => true,
                    OnHasExited = () => true,
                    StandardOutput = output
                };
            };

            using (TestSpecCpu2017Executor specCpuExecutor = new TestSpecCpu2017Executor(this.mockFixture.Dependencies, this.mockFixture.Parameters))
            {
                await specCpuExecutor.ExecuteAsync(CancellationToken.None).ConfigureAwait(false);
            }

            Assert.AreEqual(processCount, expectedCommands.Count);
        }

        [Test]
        public async Task SpecCpu2017ExecutorExecutesTheCorrectCommandsWithSpecificBenchmarksInLinux()
        {
            this.SetupLinux();
            ProcessStartInfo expectedInfo = new ProcessStartInfo();

            this.mockFixture.Parameters = new Dictionary<string, IConvertible>()
            {
                { nameof(SpecCpuExecutor.SpecProfile), "intrate" },
                { nameof(SpecCpuExecutor.Benchmarks), "549.fotonik3d_r" },
                { nameof(SpecCpuExecutor.PackageName), "speccpu" },
                { nameof(SpecCpuExecutor.RunPeak), true },
                { nameof(SpecCpuExecutor.ThreadCount), 8 },
                { nameof(SpecCpuExecutor.CopyCount), 4 }
            };

            int coreCount = Environment.ProcessorCount;
            List<string> expectedCommands = new List<string>
            {
                $"sudo mount -t iso9660 -o ro,exec,loop {this.mockPackage.Path}/speccpu.iso {this.mockFixture.GetPackagePath()}/speccpu_mount",
                $"sudo ./install.sh -f -d {this.mockPackage.Path}",
                $"sudo gcc -dumpversion",
                $"sudo chmod -R ugo=rwx {this.mockPackage.Path}",
                $"sudo umount {this.mockFixture.GetPackagePath()}/speccpu_mount",
                $"bash runspeccpu.sh \"--config vc-linux-x64-2017.cfg --iterations 2 --copies 4 --threads 8 --tune all --noreportable 549.fotonik3d_r\""
            };

            int processCount = 0;
            this.mockFixture.ProcessManager.OnCreateProcess = (exe, arguments, workingDir) =>
            {
                Assert.AreEqual(expectedCommands.ElementAt(processCount), $"{exe} {arguments}");
                processCount++;

                if (exe == "sudo" && arguments == "gcc -dumpversion")
                {
                    return new InMemoryProcess
                    {
                        StartInfo = new ProcessStartInfo
                        {
                            FileName = exe,
                            Arguments = arguments
                        },
                        StandardOutput = new ConcurrentBuffer(new StringBuilder("10")),
                        ExitCode = 0,
                        OnStart = () => true,
                        OnHasExited = () => true
                    };
                }
                else
                {
                    return new InMemoryProcess
                    {
                        StartInfo = new ProcessStartInfo
                        {
                            FileName = exe,
                            Arguments = arguments
                        },
                        ExitCode = 0,
                        OnStart = () => true,
                        OnHasExited = () => true
                    };
                }
            };

            using (TestSpecCpu2017Executor specCpuExecutor = new TestSpecCpu2017Executor(this.mockFixture.Dependencies, this.mockFixture.Parameters))
            {
                await specCpuExecutor.ExecuteAsync(CancellationToken.None).ConfigureAwait(false);
            }

            Assert.AreEqual(expectedCommands.Count, processCount);
        }

        [Test]
        public async Task SpecCpu2017ExecutorExecutesTheCorrectCommandsWithDifferentProfilesInLinux()
        {
            this.SetupLinux();
            ProcessStartInfo expectedInfo = new ProcessStartInfo();
            this.mockFixture.Parameters = new Dictionary<string, IConvertible>()
            {
                { nameof(SpecCpuExecutor.SpecProfile), "fprate" },
                { nameof(SpecCpuExecutor.Benchmarks), "fprate" },
                { nameof(SpecCpuExecutor.PackageName), "speccpu" },
                { nameof(SpecCpuExecutor.RunPeak), false },
            };

            bool commandCalled = false;
            this.mockFixture.ProcessManager.OnCreateProcess = (exe, arguments, workingDir) =>
            {
                int coreCount = Environment.ProcessorCount;
                if (arguments == $"runspeccpu.sh \"--config vc-linux-x64-2017.cfg --iterations 2 --copies {coreCount} --threads {coreCount} --tune base --reportable fprate\"")
                {
                    commandCalled = true;
                }

                return new InMemoryProcess
                {
                    StartInfo = new ProcessStartInfo
                    {
                        FileName = exe,
                        Arguments = arguments
                    },
                    ExitCode = 0,
                    OnStart = () => true,
                    OnHasExited = () => true
                };
            };

            using (TestSpecCpu2017Executor specCpuExecutor = new TestSpecCpu2017Executor(this.mockFixture.Dependencies, this.mockFixture.Parameters))
            {
                await specCpuExecutor.ExecuteAsync(EventContext.None, CancellationToken.None).ConfigureAwait(false);
            }

            Assert.IsTrue(commandCalled);

            this.mockFixture.Parameters = new Dictionary<string, IConvertible>()
            {
                { nameof(SpecCpuExecutor.SpecProfile), "intspeed" },
                { nameof(SpecCpuExecutor.Benchmarks), "intspeed" },
                { nameof(SpecCpuExecutor.PackageName), "speccpu" },
                { nameof(SpecCpuExecutor.RunPeak), true }
            };

            commandCalled = false;
            int coreCount = Environment.ProcessorCount;

            this.mockFixture.ProcessManager.OnCreateProcess = (exe, arguments, workingDir) =>
            {
                if (arguments == $"runspeccpu.sh \"--config vc-linux-x64-2017.cfg --iterations 2 --copies {coreCount} --threads {coreCount} --tune all --reportable intspeed\"")
                {
                    commandCalled = true;
                }

                return new InMemoryProcess
                {
                    StartInfo = new ProcessStartInfo
                    {
                        FileName = exe,
                        Arguments = arguments
                    },
                    ExitCode = 0,
                    OnStart = () => true,
                    OnHasExited = () => true
                };
            };

            using (TestSpecCpu2017Executor specCpuExecutor = new TestSpecCpu2017Executor(this.mockFixture.Dependencies, this.mockFixture.Parameters))
            {
                await specCpuExecutor.ExecuteAsync(EventContext.None, CancellationToken.None).ConfigureAwait(false);
            }

            Assert.IsTrue(commandCalled);

            this.mockFixture.Parameters = new Dictionary<string, IConvertible>()
            {
                { nameof(SpecCpuExecutor.SpecProfile), "intspeed" },
                { nameof(SpecCpuExecutor.Benchmarks), "intspeed" },
                { nameof(SpecCpuExecutor.PackageName), "speccpu" },
                { nameof(SpecCpuExecutor.IterationCount), 1 },
                { nameof(SpecCpuExecutor.RunPeak), true }
            };
            commandCalled = false;

            this.mockFixture.ProcessManager.OnCreateProcess = (exe, arguments, workingDir) =>
            {
                if (arguments == $"runspeccpu.sh \"--config vc-linux-x64-2017.cfg --iterations 1 --copies {coreCount} --threads {coreCount} --tune all --noreportable intspeed\"")
                {
                    commandCalled = true;
                }

                return new InMemoryProcess
                {
                    StartInfo = new ProcessStartInfo
                    {
                        FileName = exe,
                        Arguments = arguments
                    },
                    ExitCode = 0,
                    OnStart = () => true,
                    OnHasExited = () => true
                };
            };

            using (TestSpecCpu2017Executor specCpuExecutor = new TestSpecCpu2017Executor(this.mockFixture.Dependencies, this.mockFixture.Parameters))
            {
                await specCpuExecutor.ExecuteAsync(EventContext.None, CancellationToken.None).ConfigureAwait(false);
            }

            Assert.IsTrue(commandCalled);
        }

        [Test]
        public async Task SpecCpu2017ExecutorExecutesTheCorrectCommandsWithDifferentProfilesInWindows()
        {
            this.SetupWindows();
            ProcessStartInfo expectedInfo = new ProcessStartInfo();
            this.mockFixture.Parameters = new Dictionary<string, IConvertible>()
            {
                { nameof(SpecCpuExecutor.SpecProfile), "fprate" },
                { nameof(SpecCpuExecutor.Benchmarks), "fprate" },
                { nameof(SpecCpuExecutor.PackageName), "speccpu" },
                { nameof(SpecCpuExecutor.RunPeak), false },
            };

            bool commandCalled = false;
            int coreCount = Environment.ProcessorCount;

            this.mockFixture.ProcessManager.OnCreateProcess = (exe, arguments, workingDir) =>
            {
                if (arguments == $"/c runspeccpu.bat --config vc-win-x64-2017.cfg --iterations 2 --copies {coreCount} --threads {coreCount} --tune base --noreportable fprate")
                {
                    commandCalled = true;
                }

                return new InMemoryProcess
                {
                    StartInfo = new ProcessStartInfo
                    {
                        FileName = exe,
                        Arguments = arguments
                    },
                    ExitCode = 0,
                    OnStart = () => true,
                    OnHasExited = () => true
                };
            };

            using (TestSpecCpu2017Executor specCpuExecutor = new TestSpecCpu2017Executor(this.mockFixture.Dependencies, this.mockFixture.Parameters))
            {
                await specCpuExecutor.ExecuteAsync(EventContext.None, CancellationToken.None).ConfigureAwait(false);
            }

            Assert.IsTrue(commandCalled);

            this.mockFixture.Parameters = new Dictionary<string, IConvertible>()
            {
                { nameof(SpecCpuExecutor.SpecProfile), "intspeed" },
                { nameof(SpecCpuExecutor.Benchmarks), "intspeed" },
                { nameof(SpecCpuExecutor.PackageName), "speccpu" },
                { nameof(SpecCpuExecutor.RunPeak), true }
            };

            commandCalled = false;
            this.mockFixture.ProcessManager.OnCreateProcess = (exe, arguments, workingDir) =>
            {
                if (arguments == $"/c runspeccpu.bat --config vc-win-x64-2017.cfg --iterations 2 --copies {coreCount} --threads {coreCount} --tune all --noreportable intspeed")
                {
                    commandCalled = true;
                }

                return new InMemoryProcess
                {
                    StartInfo = new ProcessStartInfo
                    {
                        FileName = exe,
                        Arguments = arguments
                    },
                    ExitCode = 0,
                    OnStart = () => true,
                    OnHasExited = () => true
                };
            };

            using (TestSpecCpu2017Executor specCpuExecutor = new TestSpecCpu2017Executor(this.mockFixture.Dependencies, this.mockFixture.Parameters))
            {
                await specCpuExecutor.ExecuteAsync(EventContext.None, CancellationToken.None).ConfigureAwait(false);
            }

            Assert.IsTrue(commandCalled);
        }

        [Test]
        public async Task SpecCpu2017ExecutorAppliesGcc15WorkaroundWhenGccVersionIs15OrGreaterOnLinux()
        {
            this.SetupLinux();

            string writtenConfigText = null;
            this.mockFixture.File.Setup(f => f.WriteAllTextAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .Callback<string, string, CancellationToken>((path, content, token) => writtenConfigText = content)
                .Returns(Task.CompletedTask);

            this.mockFixture.ProcessManager.OnCreateProcess = (exe, arguments, workingDir) =>
            {
                if (exe == "sudo" && arguments == "gcc -dumpversion")
                {
                    return new InMemoryProcess
                    {
                        StartInfo = new ProcessStartInfo { FileName = exe, Arguments = arguments },
                        StandardOutput = new ConcurrentBuffer(new StringBuilder("15")),
                        ExitCode = 0,
                        OnStart = () => true,
                        OnHasExited = () => true
                    };
                }

                return new InMemoryProcess
                {
                    StartInfo = new ProcessStartInfo { FileName = exe, Arguments = arguments },
                    ExitCode = 0,
                    OnStart = () => true,
                    OnHasExited = () => true
                };
            };

            using (TestSpecCpu2017Executor specCpuExecutor = new TestSpecCpu2017Executor(this.mockFixture.Dependencies, this.mockFixture.Parameters))
            {
                await specCpuExecutor.ExecuteAsync(CancellationToken.None).ConfigureAwait(false);
            }

            Assert.IsNotNull(writtenConfigText);
            Assert.IsTrue(writtenConfigText.Contains("%define GCCge15"), "Config should contain '%define GCCge15' when GCC version is 15 or greater.");
            Assert.IsTrue(writtenConfigText.Contains("%define GCCge14"), "Config should also contain '%define GCCge14' when GCC version is 15 or greater.");
            Assert.IsTrue(writtenConfigText.Contains("%define GCCge10"), "Config should also contain '%define GCCge10' when GCC version is 15 or greater.");
            Assert.IsFalse(writtenConfigText.Contains("$Gcc15Workaround$"), "Placeholder '$Gcc15Workaround$' should be replaced.");
            Assert.IsFalse(writtenConfigText.Contains("$Gcc14Workaround$"), "Placeholder '$Gcc14Workaround$' should be replaced.");
            Assert.IsFalse(writtenConfigText.Contains("$Gcc10Workaround$"), "Placeholder '$Gcc10Workaround$' should be replaced.");
            Assert.IsTrue(writtenConfigText.Contains("-ftree-parallelize-loops=8"), "Config should use the configured thread count.");
            Assert.IsFalse(writtenConfigText.Contains("$Threads$"), "Placeholder '$Threads$' should be replaced.");
        }

        [Test]
        public async Task SpecCpu2017ExecutorDoesNotApplyGcc15WorkaroundWhenGccVersionIsLessThan15OnLinux()
        {
            this.SetupLinux();

            string writtenConfigText = null;
            this.mockFixture.File.Setup(f => f.WriteAllTextAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .Callback<string, string, CancellationToken>((path, content, token) => writtenConfigText = content)
                .Returns(Task.CompletedTask);

            this.mockFixture.ProcessManager.OnCreateProcess = (exe, arguments, workingDir) =>
            {
                if (exe == "sudo" && arguments == "gcc -dumpversion")
                {
                    return new InMemoryProcess
                    {
                        StartInfo = new ProcessStartInfo { FileName = exe, Arguments = arguments },
                        StandardOutput = new ConcurrentBuffer(new StringBuilder("10")),
                        ExitCode = 0,
                        OnStart = () => true,
                        OnHasExited = () => true
                    };
                }

                return new InMemoryProcess
                {
                    StartInfo = new ProcessStartInfo { FileName = exe, Arguments = arguments },
                    ExitCode = 0,
                    OnStart = () => true,
                    OnHasExited = () => true
                };
            };

            using (TestSpecCpu2017Executor specCpuExecutor = new TestSpecCpu2017Executor(this.mockFixture.Dependencies, this.mockFixture.Parameters))
            {
                await specCpuExecutor.ExecuteAsync(CancellationToken.None).ConfigureAwait(false);
            }

            Assert.IsNotNull(writtenConfigText);
            Assert.IsFalse(writtenConfigText.Contains("%define GCCge15"), "Config should NOT contain '%define GCCge15' when GCC version is less than 15.");
            Assert.IsFalse(writtenConfigText.Contains("%define GCCge14"), "Config should NOT contain '%define GCCge14' when GCC version is less than 14.");
            Assert.IsTrue(writtenConfigText.Contains("%define GCCge10"), "Config should contain '%define GCCge10' when GCC version is 10.");
            Assert.IsFalse(writtenConfigText.Contains("$Gcc15Workaround$"), "Placeholder '$Gcc15Workaround$' should be replaced.");
            Assert.IsFalse(writtenConfigText.Contains("$Gcc14Workaround$"), "Placeholder '$Gcc14Workaround$' should be replaced.");
            Assert.IsFalse(writtenConfigText.Contains("$Gcc10Workaround$"), "Placeholder '$Gcc10Workaround$' should be replaced.");
        }

        [Test]
        public async Task SpecCpu2017ExecutorAppliesGcc14WorkaroundWhenGccVersionIs14OnLinux()
        {
            this.SetupLinux();

            string writtenConfigText = null;
            this.mockFixture.File.Setup(f => f.WriteAllTextAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .Callback<string, string, CancellationToken>((path, content, token) => writtenConfigText = content)
                .Returns(Task.CompletedTask);

            this.mockFixture.ProcessManager.OnCreateProcess = (exe, arguments, workingDir) => new InMemoryProcess
            {
                StartInfo = new ProcessStartInfo { FileName = exe, Arguments = arguments },
                StandardOutput = new ConcurrentBuffer(new StringBuilder(exe == "sudo" && arguments == "gcc -dumpversion" ? "14" : string.Empty)),
                ExitCode = 0,
                OnStart = () => true,
                OnHasExited = () => true
            };

            using (TestSpecCpu2017Executor specCpuExecutor = new TestSpecCpu2017Executor(this.mockFixture.Dependencies, this.mockFixture.Parameters))
            {
                await specCpuExecutor.ExecuteAsync(CancellationToken.None).ConfigureAwait(false);
            }

            Assert.IsNotNull(writtenConfigText);
            Assert.IsTrue(writtenConfigText.Contains("%define GCCge14"), "Config should contain '%define GCCge14' when GCC version is 14.");
            Assert.IsTrue(writtenConfigText.Contains("%define GCCge10"), "Config should contain '%define GCCge10' when GCC version is 14.");
            Assert.IsFalse(writtenConfigText.Contains("%define GCCge15"), "Config should NOT contain '%define GCCge15' when GCC version is 14.");
            Assert.IsTrue(writtenConfigText.Contains("EXTRA_CFLAGS = -fno-strict-aliasing -Wno-error=implicit-int"), "Config should downgrade implicit-int errors for 527.cam4_r/627.cam4_s.");
            Assert.IsFalse(writtenConfigText.Contains("$Gcc14Workaround$"), "Placeholder '$Gcc14Workaround$' should be replaced.");
        }

        [TestCase("intrate", "0-3", "$SPECCOPYNUM", null)]
        [TestCase("intrate", "0,1,48,49", "$BIND", "bind = 0,1,48,49")]
        [TestCase("intrate", "2,4,8,10", "$BIND", "bind = 2,4,8,10")]
        [TestCase("fprate", "2,4,8,10", "$BIND", "bind = 2,4,8,10")]
        public async Task SpecCpu2017ExecutorPinsRateCopies(string profile, string cpuIds, string copyCpu, string expectedBind)
        {
            this.SetupLinux();
            this.SetupInstalledAffinityRun(cpuIds);
            this.mockFixture.Parameters[nameof(SpecCpuExecutor.SpecProfile)] = profile;
            this.mockFixture.Parameters[nameof(SpecCpuExecutor.Benchmarks)] = profile;

            string pinnedConfig = null;
            string pinnedPath = null;
            this.mockFixture.File.Setup(f => f.WriteAllTextAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .Callback<string, string, CancellationToken>((path, content, token) =>
                {
                    pinnedPath = path;
                    pinnedConfig = content;
                })
                .Returns(Task.CompletedTask);

            List<string> commands = new List<string>();
            this.mockFixture.ProcessManager.OnCreateProcess = (exe, arguments, workingDir) =>
            {
                commands.Add($"{exe} {arguments}");
                return new InMemoryProcess
                {
                    StartInfo = new ProcessStartInfo { FileName = exe, Arguments = arguments },
                    ExitCode = 0,
                    OnStart = () => true,
                    OnHasExited = () => true
                };
            };

            using (TestSpecCpu2017Executor executor = new TestSpecCpu2017Executor(this.mockFixture.Dependencies, this.mockFixture.Parameters))
            {
                await executor.ExecuteAsync(CancellationToken.None).ConfigureAwait(false);
            }

            StringAssert.Contains("vc-linux-x64-2017-affinity-", Path.GetFileName(pinnedPath));
            StringAssert.Contains($"submit = numactl --localalloc --physcpubind={copyCpu} -- $command", pinnedConfig);
            if (expectedBind != null)
            {
                StringAssert.Contains(expectedBind, pinnedConfig);
            }

            Assert.IsTrue(commands.Any(command => command == "numactl --version"));
            Assert.IsTrue(commands.Any(command => command == $"numactl --localalloc -C {cpuIds} true"));
            Assert.IsTrue(commands.Any(command => command.Contains($"--config {Path.GetFileName(pinnedPath)}") && command.Contains("--copies 4")));
        }

        [TestCase(2, 2, "0,48", "0,48", null)]
        [TestCase(2, 3, "0,1,48", "0,1,48", null)]
        [TestCase(2, 4, "0,1,48,49", "0,1,48,49", null)]
        [TestCase(2, 40, "0-19,48-67", "0,1,2,3,4,5,6,7,8,9,10,11,12,13,14,15,16,17,18,19,48,49,50,51,52,53,54,55,56,57,58,59,60,61,62,63,64,65,66,67", null)]
        [TestCase(3, 2, "0,32", "0,32", null)]
        [TestCase(3, 3, "0,32,64", "0,32,64", null)]
        [TestCase(3, 6, "0,1,32,33,64,65", "0,1,32,33,64,65", null)]
        [TestCase(3, 8, "0-2,32-34,64,65", "0,1,2,32,33,34,64,65", null)]
        [TestCase(3, 12, "0-3,32-35,64-67", "0,1,2,3,32,33,34,35,64,65,66,67", null)]
        [TestCase(3, 13, "0-4,32-35,64-67", "0,1,2,3,4,32,33,34,35,64,65,66,67", null)]
        [TestCase(3, 14, "0-4,32-36,64-67", "0,1,2,3,4,32,33,34,35,36,64,65,66,67", null)]
        [TestCase(3, 40, "0-13,32-44,64-76", "0,1,2,3,4,5,6,7,8,9,10,11,12,13,32,33,34,35,36,37,38,39,40,41,42,43,44,64,65,66,67,68,69,70,71,72,73,74,75,76", null)]
        [TestCase(2, 2, "0,48", "0,48", "symmetric")]
        [TestCase(2, 4, "0,1,48,49", "0,1,48,49", "SyMmEtRiC")]
        public async Task SpecCpu2017ExecutorSelectsSymmetricNumaAffinity(int nodeCount, int copyCount, string expectedCoreSpec, string expectedCpus, string affinity)
        {
            this.SetupLinux(Architecture.Arm64);
            this.SetupInstalledAffinityRun(affinity ?? string.Empty);
            this.mockFixture.Parameters[nameof(SpecCpuExecutor.EnableNumaProcessorAffinitySymmetric)] = affinity == null;
            this.mockFixture.Parameters[nameof(SpecCpuExecutor.CopyCount)] = copyCount;

            int coresPerNode = 96 / nodeCount;
            string topology = $"available: {nodeCount} nodes (0-{nodeCount - 1})\n" + string.Join("\n", Enumerable.Range(0, nodeCount).Select(node =>
                $"node {node} cpus: {string.Join(" ", Enumerable.Range(node * coresPerNode, coresPerNode))}\nnode {node} size: 16000 MB\nnode {node} free: 12000 MB"));

            string pinnedConfig = null;
            this.mockFixture.File.Setup(f => f.WriteAllTextAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .Callback<string, string, CancellationToken>((path, content, token) => pinnedConfig = content)
                .Returns(Task.CompletedTask);

            List<string> commands = new List<string>();
            this.mockFixture.ProcessManager.OnCreateProcess = (exe, arguments, workingDir) =>
            {
                commands.Add($"{exe} {arguments}");
                return new InMemoryProcess
                {
                    StartInfo = new ProcessStartInfo { FileName = exe, Arguments = arguments },
                    StandardOutput = new ConcurrentBuffer(new StringBuilder(exe == "numactl" && arguments == "--hardware" ? topology : string.Empty)),
                    ExitCode = 0,
                    OnStart = () => true,
                    OnHasExited = () => true
                };
            };

            using (TestSpecCpu2017Executor executor = new TestSpecCpu2017Executor(this.mockFixture.Dependencies, this.mockFixture.Parameters))
            {
                Assert.IsTrue(executor.EnableNumaProcessorAffinitySymmetric);
                await executor.ExecuteAsync(CancellationToken.None).ConfigureAwait(false);
                Assert.IsTrue(executor.EnableNumaProcessorAffinitySymmetric);
            }

            StringAssert.Contains($"bind = {expectedCpus}", pinnedConfig);
            StringAssert.Contains("submit = numactl --localalloc --physcpubind=$BIND -- $command", pinnedConfig);
            Assert.IsTrue(commands.Any(command => command == $"numactl --localalloc -C {expectedCoreSpec} true"));
            Assert.IsTrue(commands.Any(command => command.Contains($"--copies {copyCount}")));
            EventContext selection = (EventContext)this.mockFixture.Logger.Single(entry => entry.Item2.Name.EndsWith(".SymmetricAffinitySelected", StringComparison.Ordinal)).Item3;
            Assert.AreEqual(expectedCpus, selection.Properties["cpuIds"]);
            Assert.AreEqual(true, selection.Properties["pinningEnabled"]);
            Assert.AreEqual(expectedCoreSpec, ((IDictionary<string, object>)selection.Properties["metadata_scenario"])["NumaProcessorAffinity"]);
        }

        [TestCase(64, "0-31,64-95")]
        [TestCase(40, "0-31,64-67,80-83")]
        [TestCase(41, "0-31,64-68,80-83")]
        [TestCase(4, "0,1,16,17")]
        public async Task SpecCpu2017ExecutorSelectsSymmetricNumaAffinityOnBifurcatedNodeCpuRanges(int copyCount, string expectedCoreSpec)
        {
            this.SetupLinux(Architecture.Arm64);
            this.SetupInstalledAffinityRun(string.Empty);
            this.mockFixture.Parameters[nameof(SpecCpuExecutor.EnableNumaProcessorAffinitySymmetric)] = true;
            this.mockFixture.Parameters[nameof(SpecCpuExecutor.CopyCount)] = copyCount;

            // Each NUMA node owns two non-contiguous CPU ranges (e.g. node0 = 0-15 and 64-79).
            IEnumerable<int> node0 = Enumerable.Range(0, 16).Concat(Enumerable.Range(64, 16));
            IEnumerable<int> node1 = Enumerable.Range(16, 16).Concat(Enumerable.Range(80, 16));
            string topology = "available: 2 nodes (0-1)\n" +
                $"node 0 cpus: {string.Join(" ", node0)}\nnode 0 size: 16000 MB\nnode 0 free: 12000 MB\n" +
                $"node 1 cpus: {string.Join(" ", node1)}\nnode 1 size: 16000 MB\nnode 1 free: 12000 MB";

            string pinnedConfig = null;
            this.mockFixture.File.Setup(f => f.WriteAllTextAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .Callback<string, string, CancellationToken>((path, content, token) => pinnedConfig = content)
                .Returns(Task.CompletedTask);

            List<string> commands = new List<string>();
            this.mockFixture.ProcessManager.OnCreateProcess = (exe, arguments, workingDir) =>
            {
                commands.Add($"{exe} {arguments}");
                return new InMemoryProcess
                {
                    StartInfo = new ProcessStartInfo { FileName = exe, Arguments = arguments },
                    StandardOutput = new ConcurrentBuffer(new StringBuilder(exe == "numactl" && arguments == "--hardware" ? topology : string.Empty)),
                    ExitCode = 0,
                    OnStart = () => true,
                    OnHasExited = () => true
                };
            };

            using (TestSpecCpu2017Executor executor = new TestSpecCpu2017Executor(this.mockFixture.Dependencies, this.mockFixture.Parameters))
            {
                await executor.ExecuteAsync(CancellationToken.None).ConfigureAwait(false);
            }

            string expectedCpus = string.Join(",", ProcessAffinityConfiguration.ParseCoreList(expectedCoreSpec).OrderBy(cpu => cpu));
            StringAssert.Contains($"bind = {expectedCpus}", pinnedConfig);
            Assert.IsTrue(commands.Any(command => command == $"numactl --localalloc -C {expectedCoreSpec} true"));
            EventContext selection = (EventContext)this.mockFixture.Logger.Single(entry => entry.Item2.Name.EndsWith(".SymmetricAffinitySelected", StringComparison.Ordinal)).Item3;
            Assert.AreEqual(expectedCpus, selection.Properties["cpuIds"]);
            Assert.AreEqual(expectedCoreSpec, ((IDictionary<string, object>)selection.Properties["metadata_scenario"])["NumaProcessorAffinity"]);
        }

        [Test]
        public void SpecCpu2017ExecutorRejectsManualAndSymmetricAffinityTogether()
        {
            this.SetupLinux();
            this.SetupInstalledAffinityRun("0-3");
            this.mockFixture.Parameters[nameof(SpecCpuExecutor.EnableNumaProcessorAffinitySymmetric)] = true;

            using (TestSpecCpu2017Executor executor = new TestSpecCpu2017Executor(this.mockFixture.Dependencies, this.mockFixture.Parameters))
            {
                Assert.ThrowsAsync<ArgumentException>(async () => await executor.ExecuteAsync(CancellationToken.None));
            }
        }

        [Test]
        public void SpecCpu2017ExecutorRejectsSymmetricAffinityWhenTopologyIsUnreadable()
        {
            this.SetupLinux();
            this.SetupInstalledAffinityRun(string.Empty);
            this.mockFixture.Parameters[nameof(SpecCpuExecutor.EnableNumaProcessorAffinitySymmetric)] = true;
            this.mockFixture.ProcessManager.OnCreateProcess = (exe, arguments, workingDir) => new InMemoryProcess
            {
                StartInfo = new ProcessStartInfo { FileName = exe, Arguments = arguments },
                StandardOutput = new ConcurrentBuffer(new StringBuilder("invalid topology")),
                ExitCode = 0,
                OnStart = () => true,
                OnHasExited = () => true
            };

            using (TestSpecCpu2017Executor executor = new TestSpecCpu2017Executor(this.mockFixture.Dependencies, this.mockFixture.Parameters))
            {
                Assert.ThrowsAsync<DependencyException>(async () => await executor.ExecuteAsync(CancellationToken.None));
            }
        }

        [Test]
        public void SpecCpu2017ExecutorRejectsSymmetricAffinityOnSpeedRuns()
        {
            this.SetupLinux();
            this.SetupInstalledAffinityRun(string.Empty);
            this.mockFixture.Parameters[nameof(SpecCpuExecutor.EnableNumaProcessorAffinitySymmetric)] = true;
            this.mockFixture.Parameters[nameof(SpecCpuExecutor.SpecProfile)] = "intspeed";

            using (TestSpecCpu2017Executor executor = new TestSpecCpu2017Executor(this.mockFixture.Dependencies, this.mockFixture.Parameters))
            {
                Assert.ThrowsAsync<NotSupportedException>(async () => await executor.ExecuteAsync(CancellationToken.None));
            }
        }

        [Test]
        public void SpecCpu2017ExecutorRejectsSymmetricAffinityWhenTopologyHasTooFewCpus()
        {
            this.SetupLinux();
            this.SetupInstalledAffinityRun(string.Empty);
            this.mockFixture.Parameters[nameof(SpecCpuExecutor.EnableNumaProcessorAffinitySymmetric)] = true;
            this.mockFixture.ProcessManager.OnCreateProcess = (exe, arguments, workingDir) => new InMemoryProcess
            {
                StartInfo = new ProcessStartInfo { FileName = exe, Arguments = arguments },
                StandardOutput = new ConcurrentBuffer(new StringBuilder("available: 1 nodes (0)\nnode 0 cpus: 0 1\nnode 0 size: 16000 MB\nnode 0 free: 12000 MB")),
                ExitCode = 0,
                OnStart = () => true,
                OnHasExited = () => true
            };

            using (TestSpecCpu2017Executor executor = new TestSpecCpu2017Executor(this.mockFixture.Dependencies, this.mockFixture.Parameters))
            {
                Assert.ThrowsAsync<ArgumentException>(async () => await executor.ExecuteAsync(CancellationToken.None));
            }
        }

        [TestCase("", false, Architecture.X64)]
        [TestCase("0-3", true, Architecture.X64)]
        [TestCase("0-3", true, Architecture.Arm64)]
        public async Task SpecCpu2017ExecutorPreservesSuiteTelemetryAndMetadataWithOptionalAffinity(string numaProcessorAffinity, bool pinned, Architecture architecture)
        {
            this.SetupLinux(architecture);
            this.SetupInstalledAffinityRun(numaProcessorAffinity);
            this.mockFixture.Parameters[nameof(SpecCpuExecutor.Scenario)] = "ExecuteSPECBenchmark";
            string topology = "available: 2 nodes (0-1)\nnode 0 cpus: 0 1\nnode 0 size: 16000 MB\nnode 0 free: 12000 MB\nnode 1 cpus: 2 3\nnode 1 size: 16000 MB\nnode 1 free: 11000 MB";

            string configurationFile = null;
            this.mockFixture.File.Setup(f => f.WriteAllTextAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .Callback<string, string, CancellationToken>((path, content, token) => configurationFile = Path.GetFileName(path))
                .Returns(Task.CompletedTask);

            List<string> commands = new List<string>();
            this.mockFixture.ProcessManager.OnCreateProcess = (exe, arguments, workingDir) =>
            {
                commands.Add($"{exe} {arguments}");
                return new InMemoryProcess
                {
                    StartInfo = new ProcessStartInfo { FileName = exe, Arguments = arguments },
                    StandardOutput = new ConcurrentBuffer(new StringBuilder(exe == "numactl" && arguments == "--hardware" ? topology : string.Empty)),
                    ExitCode = 0,
                    OnStart = () => true,
                    OnHasExited = () => true
                };
            };

            using (TestSpecCpu2017Executor executor = new TestSpecCpu2017Executor(this.mockFixture.Dependencies, this.mockFixture.Parameters))
            {
                await executor.ExecuteAsync(CancellationToken.None).ConfigureAwait(false);
            }

            string expectedConfig = pinned ? configurationFile : $"vc-linux-{(architecture == Architecture.Arm64 ? "arm64" : "x64")}-2017.cfg";
            Assert.AreEqual(pinned, commands.Any(command => command == "numactl --version"));
            Assert.AreEqual(pinned, commands.Any(command => command == "numactl --hardware"));
            Assert.AreEqual(1, commands.Count(command => command.StartsWith("bash runspeccpu.sh", StringComparison.Ordinal)));
            Assert.IsTrue(commands.Any(command => command.Contains($"--config {expectedConfig}") && command.EndsWith("--reportable intrate\"")));

            var topologyEvents = this.mockFixture.Logger.Where(entry => entry.Item2.Name.EndsWith(".NumactlTopology", StringComparison.Ordinal)).ToList();
            Assert.AreEqual(pinned ? 1 : 0, topologyEvents.Count);
            if (pinned)
            {
                EventContext topologyContext = (EventContext)topologyEvents.Single().Item3;
                Assert.AreEqual("0,1,2,3", topologyContext.Properties["cpuIds"]);
                Assert.AreEqual(true, topologyContext.Properties["available"]);
                Assert.AreEqual(topology, topologyContext.Properties["topology"]);
            }

            EventContext runContext = (EventContext)this.mockFixture.Logger.Single(entry => entry.Item2.Name.EndsWith(".RunStarted", StringComparison.Ordinal)).Item3;
            Assert.AreEqual("ExecuteSPECBenchmark", runContext.Properties["scenario"]);
            Assert.AreEqual(pinned, runContext.Properties["pinningEnabled"]);
            Assert.AreEqual(expectedConfig, runContext.Properties["configurationFile"]);

            EventContext metricsContext = (EventContext)this.mockFixture.Logger.Single(entry => entry.Item2.Name.EndsWith(".MetricsCaptured", StringComparison.Ordinal)).Item3;
            IDictionary<string, object> metadata = (IDictionary<string, object>)metricsContext.Properties["metadata_scenario"];
            Assert.AreEqual("SPECcpu/intrate", metadata["toolName"]);
            StringAssert.Contains($"--config {expectedConfig}", metadata["toolArguments"].ToString());
        }

        [TestCase("csv")]
        [TestCase("txt")]
        public async Task SpecCpu2017ExecutorLogsBenchmarkStartAndCompletionTimesFromSpecResults(string extension)
        {
            this.SetupLinux();
            this.SetupInstalledAffinityRun(string.Empty);
            this.mockFixture.Parameters[nameof(SpecCpuExecutor.Scenario)] = "ExecuteSPECBenchmark";
            this.mockFixture.Parameters[nameof(SpecCpuExecutor.FeatureFlag)] = extension == "csv" ? "UseCsvResults" : "UseTextResults";
            string examples = Path.Combine(AppContext.BaseDirectory, "test_examples", "SpecCpu");
            string resultDirectory = this.mockFixture.Combine(this.mockPackage.Path, "result");
            string resultFile = this.mockFixture.Combine(resultDirectory, $"CPU2017.001.intrate.{extension}");
            string rawFile = this.mockFixture.Combine(resultDirectory, "CPU2017.001.intrate.rsf");
            string logFile = this.mockFixture.Combine(resultDirectory, "CPU2017.001.log");

            this.mockFixture.Directory.Setup(dir => dir.GetFiles(resultDirectory, $"CPU2017.*.{extension}", SearchOption.TopDirectoryOnly))
                .Returns(new[] { resultFile });
            this.mockFixture.Directory.Setup(dir => dir.GetFiles(resultDirectory, "CPU2017.*.log", SearchOption.TopDirectoryOnly))
                .Returns(new[] { logFile });
            this.mockFixture.File.Setup(f => f.ReadAllTextAsync(resultFile, It.IsAny<CancellationToken>()))
                .ReturnsAsync(File.ReadAllText(Path.Combine(examples, $"SpecCpuIntRateExample.{extension}")));
            this.mockFixture.File.Setup(f => f.ReadAllTextAsync(rawFile, It.IsAny<CancellationToken>()))
                .ReturnsAsync(File.ReadAllText(Path.Combine(examples, "SpecCpuCompletionExample.rsf")));
            this.mockFixture.File.Setup(f => f.ReadAllTextAsync(logFile, It.IsAny<CancellationToken>()))
                .ReturnsAsync(File.ReadAllText(Path.Combine(examples, "SpecCpuCompletionExample.log")));

            DateTime suiteEndTime = new DateTime(2026, 8, 22, 12, 0, 0, DateTimeKind.Utc);
            InMemoryProcess suiteProcess = null;
            this.mockFixture.ProcessManager.OnCreateProcess = (exe, arguments, workingDir) => suiteProcess = new InMemoryProcess
            {
                StartInfo = new ProcessStartInfo { FileName = exe, Arguments = arguments },
                ExitCode = 0,
                ExitTime = suiteEndTime,
                OnStart = () => true,
                OnHasExited = () => true
            };

            using (TestSpecCpu2017Executor executor = new TestSpecCpu2017Executor(this.mockFixture.Dependencies, this.mockFixture.Parameters))
            {
                await executor.ExecuteAsync(CancellationToken.None).ConfigureAwait(false);
            }

            Dictionary<string, DateTime> endTimes = this.mockFixture.Logger
                .Where(entry => entry.Item2.Name == "SPECcpu.ScenarioResult")
                .Select(entry => ((EventContext)entry.Item3).Properties)
                .ToDictionary(properties => (string)properties["metricName"], properties => (DateTime)properties["scenarioEndTime"]);
            Dictionary<string, DateTime> startTimes = this.mockFixture.Logger
                .Where(entry => entry.Item2.Name == "SPECcpu.ScenarioResult")
                .Select(entry => ((EventContext)entry.Item3).Properties)
                .ToDictionary(properties => (string)properties["metricName"], properties => (DateTime)properties["scenarioStartTime"]);

            Assert.AreEqual(DateTime.UnixEpoch.AddSeconds(1787398800).AddTicks(1234560), endTimes["SPECcpu-base-500.perlbench_r"]);
            Assert.AreEqual(DateTime.UnixEpoch.AddSeconds(1787402400).AddTicks(9876500), endTimes["SPECcpu-peak-500.perlbench_r"]);
            Assert.AreEqual(new DateTime(2026, 8, 22, 9, 15, 2, DateTimeKind.Local).ToUniversalTime(), endTimes["SPECcpu-base-502.gcc_r"]);
            Assert.AreEqual(endTimes["SPECcpu-base-502.gcc_r"], endTimes["SPECcpu-peak-502.gcc_r"]);
            Assert.AreEqual(suiteEndTime, endTimes["SPECcpu-base-505.mcf_r"]);
            Assert.AreEqual(suiteEndTime, endTimes["SPECrate(R)2017_int_base"]);

            Assert.AreEqual(DateTime.UnixEpoch.AddSeconds(1787398750.5), startTimes["SPECcpu-base-500.perlbench_r"]);
            Assert.AreEqual(DateTime.UnixEpoch.AddSeconds(1787402300.75), startTimes["SPECcpu-peak-500.perlbench_r"]);
            Assert.AreEqual(new DateTime(2026, 8, 22, 9, 4, 28, DateTimeKind.Local).ToUniversalTime(), startTimes["SPECcpu-base-502.gcc_r"]);
            Assert.AreEqual(startTimes["SPECcpu-base-502.gcc_r"], startTimes["SPECcpu-peak-502.gcc_r"]);
            Assert.AreEqual(suiteProcess.StartTime, startTimes["SPECcpu-base-505.mcf_r"]);
            Assert.AreEqual(suiteProcess.StartTime, startTimes["SPECrate(R)2017_int_base"]);
        }

        [TestCase("csv")]
        [TestCase("txt")]
        public async Task SpecCpu2017ExecutorLogsSpeedBenchmarkStartAndCompletionTimesFromRuncpuLog(string extension)
        {
            this.SetupLinux();
            this.SetupInstalledAffinityRun(string.Empty);
            this.mockFixture.Parameters[nameof(SpecCpuExecutor.Scenario)] = "ExecuteSPECBenchmark";
            this.mockFixture.Parameters[nameof(SpecCpuExecutor.FeatureFlag)] = extension == "csv" ? "UseCsvResults" : "UseTextResults";
            string examples = Path.Combine(AppContext.BaseDirectory, "test_examples", "SpecCpu");
            string resultDirectory = this.mockFixture.Combine(this.mockPackage.Path, "result");
            string resultFile = this.mockFixture.Combine(resultDirectory, $"CPU2017.001.intspeed.{extension}");
            string logFile = this.mockFixture.Combine(resultDirectory, "CPU2017.001.log");

            // SPECspeed raw results contain no start or completion timestamps, so they come from the runcpu log.
            this.mockFixture.Directory.Setup(dir => dir.GetFiles(resultDirectory, $"CPU2017.*.{extension}", SearchOption.TopDirectoryOnly))
                .Returns(new[] { resultFile });
            this.mockFixture.Directory.Setup(dir => dir.GetFiles(resultDirectory, "CPU2017.*.log", SearchOption.TopDirectoryOnly))
                .Returns(new[] { logFile });
            this.mockFixture.File.Setup(f => f.ReadAllTextAsync(resultFile, It.IsAny<CancellationToken>()))
                .ReturnsAsync(File.ReadAllText(Path.Combine(examples, $"SpecCpuIntSpeedExample.{extension}")));
            this.mockFixture.File.Setup(f => f.ReadAllTextAsync(logFile, It.IsAny<CancellationToken>()))
                .ReturnsAsync(File.ReadAllText(Path.Combine(examples, "SpecCpuSpeedCompletionExample.log")));

            DateTime suiteEndTime = new DateTime(2026, 8, 22, 12, 0, 0, DateTimeKind.Utc);
            InMemoryProcess suiteProcess = null;
            this.mockFixture.ProcessManager.OnCreateProcess = (exe, arguments, workingDir) => suiteProcess = new InMemoryProcess
            {
                StartInfo = new ProcessStartInfo { FileName = exe, Arguments = arguments },
                ExitCode = 0,
                ExitTime = suiteEndTime,
                OnStart = () => true,
                OnHasExited = () => true
            };

            using (TestSpecCpu2017Executor executor = new TestSpecCpu2017Executor(this.mockFixture.Dependencies, this.mockFixture.Parameters))
            {
                await executor.ExecuteAsync(CancellationToken.None).ConfigureAwait(false);
            }

            Dictionary<string, DateTime> endTimes = this.mockFixture.Logger
                .Where(entry => entry.Item2.Name == "SPECcpu.ScenarioResult")
                .Select(entry => ((EventContext)entry.Item3).Properties)
                .ToDictionary(properties => (string)properties["metricName"], properties => (DateTime)properties["scenarioEndTime"]);
            Dictionary<string, DateTime> startTimes = this.mockFixture.Logger
                .Where(entry => entry.Item2.Name == "SPECcpu.ScenarioResult")
                .Select(entry => ((EventContext)entry.Item3).Properties)
                .ToDictionary(properties => (string)properties["metricName"], properties => (DateTime)properties["scenarioStartTime"]);

            Assert.AreEqual(new DateTime(2026, 7, 22, 5, 31, 50, DateTimeKind.Local).ToUniversalTime(), endTimes["SPECcpu-base-600.perlbench_s"]);
            Assert.AreEqual(new DateTime(2026, 7, 22, 5, 58, 10, DateTimeKind.Local).ToUniversalTime(), endTimes["SPECcpu-peak-600.perlbench_s"]);
            Assert.AreEqual(suiteEndTime, endTimes["SPECcpu-base-602.gcc_s"]);

            Assert.AreEqual(new DateTime(2026, 7, 22, 5, 28, 23, DateTimeKind.Local).ToUniversalTime(), startTimes["SPECcpu-base-600.perlbench_s"]);
            Assert.AreEqual(new DateTime(2026, 7, 22, 5, 54, 45, DateTimeKind.Local).ToUniversalTime(), startTimes["SPECcpu-peak-600.perlbench_s"]);
            Assert.AreEqual(suiteProcess.StartTime, startTimes["SPECcpu-base-602.gcc_s"]);

            // The second run never finished, so its start time does not belong to the recorded end time.
            Assert.AreEqual(suiteProcess.StartTime, startTimes["SPECcpu-base-605.mcf_s"]);
        }

        [TestCase("", 1)]
        [TestCase("available: 2 nodes (0-1)\nnode 0 cpus: 0 1\nnode 0 size: 16000 MB\nnode 0 free: 12000 MB\nnode 1 cpus: 2 3\nnode 1 size: 16000 MB", 0)]
        [TestCase("available: 1 nodes (0)\nnode 0 cpus: 8 9 10 11\nnode 0 size: 16000 MB\nnode 0 free: 12000 MB", 0)]
        public async Task SpecCpu2017ExecutorReportsUnavailableTopologyWithoutBlockingTheRun(string topology, int probeExitCode)
        {
            this.SetupLinux(Architecture.Arm64);
            this.SetupInstalledAffinityRun("0-3");
            bool ranSuite = false;
            this.mockFixture.ProcessManager.OnCreateProcess = (exe, arguments, workingDir) =>
            {
                ranSuite |= exe == "bash";
                return new InMemoryProcess
                {
                    StartInfo = new ProcessStartInfo { FileName = exe, Arguments = arguments },
                    StandardOutput = new ConcurrentBuffer(new StringBuilder(exe == "numactl" && arguments == "--hardware" ? topology : string.Empty)),
                    ExitCode = exe == "numactl" && arguments == "--hardware" ? probeExitCode : 0,
                    OnStart = () => true,
                    OnHasExited = () => true
                };
            };

            using (TestSpecCpu2017Executor executor = new TestSpecCpu2017Executor(this.mockFixture.Dependencies, this.mockFixture.Parameters))
            {
                await executor.ExecuteAsync(CancellationToken.None).ConfigureAwait(false);
            }

            EventContext topologyContext = (EventContext)this.mockFixture.Logger.Single(entry => entry.Item2.Name.EndsWith(".NumactlTopology", StringComparison.Ordinal)).Item3;
            Assert.AreEqual(false, topologyContext.Properties["available"]);
            Assert.IsFalse(this.mockFixture.Logger.Any(entry => entry.Item2.Name == "SPECcpu.ScenarioResult"));
            Assert.IsTrue(ranSuite);
        }

        [TestCase("0-2")]
        [TestCase("0,invalid,2,3")]
        public void SpecCpu2017ExecutorRejectsInvalidNumaProcessorAffinity(string cpuIds)
        {
            this.SetupLinux();
            this.SetupInstalledAffinityRun(cpuIds);

            using (TestSpecCpu2017Executor executor = new TestSpecCpu2017Executor(this.mockFixture.Dependencies, this.mockFixture.Parameters))
            {
                Assert.ThrowsAsync<ArgumentException>(async () => await executor.ExecuteAsync(CancellationToken.None));
            }
        }

        [Test]
        public void SpecCpu2017ExecutorRejectsAffinityOnSpeedRuns()
        {
            this.SetupLinux();
            this.SetupInstalledAffinityRun("0-3");
            this.mockFixture.Parameters[nameof(SpecCpuExecutor.SpecProfile)] = "intspeed";

            using (TestSpecCpu2017Executor executor = new TestSpecCpu2017Executor(this.mockFixture.Dependencies, this.mockFixture.Parameters))
            {
                Assert.ThrowsAsync<NotSupportedException>(async () => await executor.ExecuteAsync(CancellationToken.None));
            }
        }

        [TestCase("--version", typeof(DependencyException))]
        [TestCase("--localalloc", typeof(ArgumentException))]
        public void SpecCpu2017ExecutorValidatesNumactl(string failingCommand, Type expectedException)
        {
            this.SetupLinux();
            this.SetupInstalledAffinityRun("0-3");
            this.mockFixture.ProcessManager.OnCreateProcess = (exe, arguments, workingDir) => new InMemoryProcess
            {
                StartInfo = new ProcessStartInfo { FileName = exe, Arguments = arguments },
                ExitCode = exe == "numactl" && arguments.StartsWith(failingCommand) ? 1 : 0,
                OnStart = () => true,
                OnHasExited = () => true
            };

            using (TestSpecCpu2017Executor executor = new TestSpecCpu2017Executor(this.mockFixture.Dependencies, this.mockFixture.Parameters))
            {
                Assert.ThrowsAsync(expectedException, async () => await executor.ExecuteAsync(CancellationToken.None));
            }
        }

        [Test]
        public void SpecCpu2017ExecutorRejectsAffinityOnWindows()
        {
            this.SetupWindows();
            this.SetupInstalledAffinityRun("0-3");

            using (TestSpecCpu2017Executor executor = new TestSpecCpu2017Executor(this.mockFixture.Dependencies, this.mockFixture.Parameters))
            {
                Assert.ThrowsAsync<NotSupportedException>(async () => await executor.ExecuteAsync(CancellationToken.None));
            }
        }

        private void SetupInstalledAffinityRun(string cpuIds)
        {
            State state = new State(new Dictionary<string, IConvertible> { ["SpecCpuInitialized"] = true });
            this.mockFixture.StateManager.OnGetState().ReturnsAsync(JObject.Parse(state.ToJson()));
            this.mockFixture.Parameters[nameof(SpecCpuExecutor.NumaProcessorAffinity)] = cpuIds;
        }

        private void SetupLinux(Architecture architecture = Architecture.X64)
        {
            this.mockFixture = new MockFixture();
            this.mockFixture.Setup(PlatformID.Unix, architecture);
            this.mockPackage = new DependencyPath("SPECcpu", this.mockFixture.PlatformSpecifics.GetPackagePath("speccpu", "1.1.8"));

            this.mockFixture.PackageManager.OnGetPackage().ReturnsAsync(this.mockPackage);

            this.mockFixture.Directory.Setup(dir => dir.GetFiles(It.IsAny<string>(), "*.iso", It.IsAny<SearchOption>()))
                .Returns(new string[] { this.mockFixture.Combine(this.mockPackage.Path, "speccpu.iso") });

            this.mockFixture.File.Reset();
            this.mockFixture.File.Setup(f => f.Exists(It.IsAny<string>()))
                .Returns(true);

            string mockProfileText = File.ReadAllText(Path.Combine(Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location), "SPEC", "mockspeccpu.cfg"));
            this.mockFixture.File.Setup(f => f.ReadAllTextAsync(It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync(mockProfileText);
            this.mockFixture.FileSystem.SetupGet(fs => fs.File).Returns(this.mockFixture.File.Object);
            this.mockFixture.FileInfo.Setup(file => file.New(It.IsAny<string>()))
                .Returns(new Mock<IFileInfo>().Object);

            this.mockFixture.Parameters = new Dictionary<string, IConvertible>()
            {
                { nameof(SpecCpuExecutor.SpecProfile), "intrate" },
                { nameof(SpecCpuExecutor.Benchmarks), "intrate" },
                { nameof(SpecCpuExecutor.PackageName), "speccpu" },
                { nameof(SpecCpuExecutor.RunPeak), true },
                { nameof(SpecCpuExecutor.ThreadCount), 8 },
                { nameof(SpecCpuExecutor.CopyCount), 4 }
            };
        }

        private void SetupWindows()
        {
            this.mockFixture = new MockFixture();
            this.mockFixture.Setup(PlatformID.Win32NT);
            this.mockPackage = new DependencyPath("SPECcpu", this.mockFixture.PlatformSpecifics.GetPackagePath("speccpu", "1.1.8"));

            this.mockFixture.PackageManager.OnGetPackage().ReturnsAsync(this.mockPackage);

            this.mockFixture.Directory.Setup(dir => dir.GetFiles(It.IsAny<string>(), "*.iso", It.IsAny<SearchOption>()))
                .Returns(new string[] { this.mockFixture.Combine(this.mockPackage.Path, "speccpu.iso") });

            this.mockFixture.File.Reset();
            this.mockFixture.File.Setup(f => f.Exists(It.IsAny<string>()))
                .Returns(true);

            string mockProfileText = File.ReadAllText(Path.Combine(Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location), "SPEC", "mockspeccpu.cfg"));
            this.mockFixture.File.Setup(f => f.ReadAllTextAsync(It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync(mockProfileText);
            this.mockFixture.FileSystem.SetupGet(fs => fs.File).Returns(this.mockFixture.File.Object);
            this.mockFixture.FileInfo.Setup(file => file.New(It.IsAny<string>()))
                .Returns(new Mock<IFileInfo>().Object);

            this.mockFixture.Parameters = new Dictionary<string, IConvertible>()
            {
                { nameof(SpecCpuExecutor.SpecProfile), "intrate" },
                { nameof(SpecCpuExecutor.Benchmarks), "intrate" },
                { nameof(SpecCpuExecutor.PackageName), "speccpu" },
                { nameof(SpecCpuExecutor.RunPeak), true },
                { nameof(SpecCpuExecutor.ThreadCount), 8 },
                { nameof(SpecCpuExecutor.CopyCount), 4 }
            };
        }

        private class TestSpecCpu2017Executor : SpecCpu2017Executor
        {
            public TestSpecCpu2017Executor(IServiceCollection dependencies, IDictionary<string, IConvertible> parameters)
                : base(dependencies, parameters)
            {
            }

            public new Task ExecuteAsync(EventContext context, CancellationToken cancellationToken)
            {
                return base.ExecuteAsync(context, cancellationToken);
            }

            public new string GetResultsFileSearchPattern(string extension = null)
            {
                return base.GetResultsFileSearchPattern(extension);
            }

            public new string GetInstallationStateId()
            {
                return base.GetInstallationStateId();
            }
        }

        private class TestSpecCpuExecutor : SpecCpuExecutor
        {
            public TestSpecCpuExecutor(IServiceCollection dependencies, IDictionary<string, IConvertible> parameters)
                : base(dependencies, parameters)
            {
            }

            public new Task ExecuteAsync(EventContext context, CancellationToken cancellationToken)
            {
                return base.ExecuteAsync(context, cancellationToken);
            }
        }
    }
}