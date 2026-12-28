// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

namespace VirtualClient
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.IO.Abstractions;
    using System.Linq;
    using System.Threading;
    using System.Threading.Tasks;
    using Microsoft.Extensions.DependencyInjection;
    using Microsoft.Extensions.Logging;
    using Microsoft.Extensions.Logging.Abstractions;
    using Newtonsoft.Json;
    using Newtonsoft.Json.Converters;
    using VirtualClient.Common.Contracts;
    using VirtualClient.Common.Extensions;
    using VirtualClient.Common.Telemetry;
    using VirtualClient.Contracts;
    using VirtualClient.Logging;

    /// <summary>
    /// Command converts the profile(s) specified from 1 format to another
    /// (e.g. JSON to YAML, YAML to JSON).
    /// </summary>
    internal class ConvertProfileCommand : ExecuteProfileCommand
    {
        /// <summary>
        /// Serializer settings to use when serializing/deserializing profiles into readable
        /// JSON files
        /// </summary>
        private static JsonSerializerSettings JsonSerializationSettings { get; } = new JsonSerializerSettings
        {
            // Format: 2012-03-21T05:40:12.340Z
            DateFormatHandling = DateFormatHandling.IsoDateFormat,
            Formatting = Formatting.Indented,
            NullValueHandling = NullValueHandling.Ignore,

            // We tried using PreserveReferenceHandling.All and Object, but ran into issues
            // when deserializing string arrays and read only dictionaries
            ReferenceLoopHandling = ReferenceLoopHandling.Error,

            // This is the default setting, but to avoid remote code execution bugs do NOT change
            // this to any other setting.
            TypeNameHandling = TypeNameHandling.None,

            // By default, serialize enum values to their string representation.
            Converters = new JsonConverter[] { new StringEnumConverter() }
        };

        /// <summary>
        /// The directory to which the converted profiles should be written.
        /// </summary>
        public string OutputPath { get; set; }

        /// <summary>
        /// Executes the operations to reset the environment.
        /// </summary>
        /// <param name="args">The arguments provided to the application on the command line.</param>
        /// <param name="dependencies">Dependencies/services created for the application.</param>
        /// <param name="cancellationTokenSource">Provides a token that can be used to cancel the command operations.</param>
        /// <returns>The exit code for the command operations.</returns>
        protected override async Task<int> ExecuteAsync(string[] args, IServiceCollection dependencies, CancellationTokenSource cancellationTokenSource)
        {
            CancellationToken cancellationToken = cancellationTokenSource.Token;
            IEnumerable<string> profiles = await this.EvaluateProfilesAsync(dependencies);

            if (profiles?.Any() == true)
            {
                foreach (string filePath in profiles)
                {
                    string profileName = Path.GetFileName(filePath);
                    string fileExtension = Path.GetExtension(filePath);

                    ConsoleLogger.Default.LogMessage($"Convert : {filePath}", EventContext.Persisted());

                    ExecutionProfile profile = await this.InitializeProfileAsync(filePath, dependencies, cancellationToken);

                    if (profile.ProfileFormat == "JSON")
                    {
                        ConsoleLogger.Default.LogMessage($"To      : {filePath.Replace(fileExtension, ".yml")}", EventContext.Persisted());
                        await this.SerializeToYamlAsync(dependencies, profileName, profile);
                    }
                    else if (profile.ProfileFormat == "YAML")
                    {
                        ConsoleLogger.Default.LogMessage($"To      : {filePath.Replace(fileExtension, ".json")}", EventContext.Persisted());
                        await this.SerializeToJsonAsync(dependencies, profileName, profile);
                    }
                }
            }

            return 0;
        }

        /// <summary>
        /// Initializes dependencies required by Virtual Client application operations.
        /// </summary>
        protected override IServiceCollection InitializeDependencies(string[] args, PlatformSpecifics platformSpecifics)
        {
            IServiceCollection dependencies = new ServiceCollection();
            ISystemManagement systemManagement = DependencyFactory.CreateSystemManager(
                Environment.MachineName,
                Guid.NewGuid().ToString(),
                platformSpecifics);

            dependencies.AddSingleton<PlatformSpecifics>(platformSpecifics);
            dependencies.AddSingleton<IFileSystem>(systemManagement.FileSystem);
            dependencies.AddSingleton<ILogger>(NullLogger.Instance);
            dependencies.AddSingleton<ISystemManagement>(systemManagement);

            return dependencies;
        }

        private async Task SerializeToJsonAsync(IServiceCollection dependencies, string profileName, ExecutionProfile profile)
        {
            IFileSystem fileSystem = dependencies.GetService<IFileSystem>();
            PlatformSpecifics platformSpecifics = dependencies.GetService<PlatformSpecifics>();

            foreach (ExecutionProfileElement component in profile.Actions.Union(profile.Monitors).Union(profile.Dependencies))
            {
                ExecutionProfileYamlShim.StandardizeParameterReferences(component.Parameters, yamlToJson: true);
            }

            string profileJson = profile.ToJson(ConvertProfileCommand.JsonSerializationSettings);
            string profileFilePath = platformSpecifics.Combine(this.OutputPath, $"{Path.GetFileNameWithoutExtension(profileName)}.json");

            await fileSystem.File.WriteAllTextAsync(profileFilePath, profileJson);
        }

        private async Task SerializeToYamlAsync(IServiceCollection dependencies, string profileName, ExecutionProfile profile)
        {
            IFileSystem fileSystem = dependencies.GetService<IFileSystem>();
            PlatformSpecifics platformSpecifics = dependencies.GetService<PlatformSpecifics>();

            foreach (ExecutionProfileElement component in profile.Actions.Union(profile.Monitors).Union(profile.Dependencies))
            {
                ExecutionProfileYamlShim.StandardizeParameterReferences(component.Parameters, jsonToYaml: true);
            }

            var yamlSerializer = new YamlDotNet.Serialization.SerializerBuilder()
                .Build();

            ExecutionProfileYamlShim profileShim = new ExecutionProfileYamlShim(profile);

            string profileYaml = yamlSerializer.Serialize(profileShim);
            string profileFilePath = platformSpecifics.Combine(this.OutputPath, $"{Path.GetFileNameWithoutExtension(profileName)}.yml");

            await fileSystem.File.WriteAllTextAsync(profileFilePath, profileYaml);
        }
    }
}