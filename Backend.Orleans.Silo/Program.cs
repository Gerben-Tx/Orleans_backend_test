using Azure.Data.Tables;
using Azure.Storage.Blobs;
using Azure.Storage.Queues;
using Backend.Orleans.SharedContracts;
using Backend.Orleans.Silo;
using Backend.Orleans.Silo.Pathfinding;
using Backend.Orleans.Silo.SignalR;
using Backend.SignalR.SharedContracts;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using OpenTelemetry;
using OpenTelemetry.Logs;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using Orleans.Configuration;

using IHost host = new HostBuilder()
    .UseOrleans(silo => {
        silo
            .UseLocalhostClustering(
                gatewayPort: 3110
            )
            .AddAzureTableGrainStorage(
                name: "tableStore",
                configureOptions: options => {
                    options.TableServiceClient = new TableServiceClient("UseDevelopmentStorage=true");
                }
            )
            .AddAzureBlobGrainStorage(
                name: "blobStore",
                configureOptions: options => {
                    options.BlobServiceClient = new BlobServiceClient("UseDevelopmentStorage=true");
                }
            )
            .AddAzureQueueStreams(
                name: "StreamProvider",
                configureOptions: builder => {
                    builder.Configure(options => {
                        options.QueueServiceClient = new QueueServiceClient("UseDevelopmentStorage=true");
                    });
                }
            )
            .AddAzureBlobGrainStorage(
                name: "PubSubStore",
                configureOptions: options => {
                    options.BlobServiceClient = new BlobServiceClient("UseDevelopmentStorage=true");
                }
            )
            .ConfigureLogging(logging => {
#if DEBUG || TESTING
                logging
                    .AddFilter("Backend.Orleans", LogLevel.Debug) // Enable debug logging only for our loggers
                    .AddFilter("Microsoft.AspNetCore.SignalR", LogLevel.Debug)
                    .AddFilter("Microsoft.AspNetCore.Http.Connections", LogLevel.Debug);
#else
                logging
                    .AddFilter("Backend.Orleans", LogLevel.Error)
                    .AddFilter("Microsoft.AspNetCore.SignalR", LogLevel.Error)
                    .AddFilter("Microsoft.AspNetCore.Http.Connections", LogLevel.Error);
#endif
                logging.AddSimpleConsole(options => {
                    options.IncludeScopes = true;
                    options.TimestampFormat = "[HH:mm:ss.fff zzz] ";
                    options.SingleLine = true;
                });
                // logging.AddOpenTelemetry(options => {
                //     options.SetResourceBuilder(ResourceBuilder.CreateDefault().AddService("Backend.Orleans"))
                //         .AddConsoleExporter();
                // });
            })
            .Configure<GrainCollectionOptions>(options => {
                options.CollectionQuantum = TimeSpan.FromSeconds(10);
                options.CollectionAge = TimeSpan.FromSeconds(11);
            })
            .UseDashboard(options => { });
    })
    .ConfigureServices(services => {
        services
            .AddSingleton<IRealtimeUpdatesOrleans>(_ => {
                HubConnection connection = new HubConnectionBuilder()
                    .WithUrl("http://localhost:5202/realtimeUpdatesHubOrleans")
                    .WithAutomaticReconnect()
                    .Build();
                connection.StartAsync();
                return connection.ServerProxy<IRealtimeUpdatesOrleans>();
            })
            .AddSingleton<IPathfindingService, PathfindingService>()
            .AddActivatedSingleton<ITickManager, TickManager>()
            .AddSingleton<IMetrics, Metrics>()
            .AddOpenTelemetry()
            .ConfigureResource(resource => resource.AddService("Backend.Orleans"))
            .WithMetrics(metrics => metrics
                .AddMeter(Metrics.MeterName)
                // .AddConsoleExporter()
                .AddPrometheusHttpListener(options => {
                    options.Port = 9184;
                    options.ConfigureHttpListener = (_, listener) => {
                        listener.Prefixes.Clear();
                        listener.Prefixes.Add(
                            $"http://+:{options.Port}/metrics/"); // Needs admin permissions. Needed for target "host.docker.internal" in prometheus
                    };
                })
            );
    })
    .Build();
await host.RunAsync();