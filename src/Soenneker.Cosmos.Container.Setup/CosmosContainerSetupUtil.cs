using System;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Azure.Cosmos;
using Microsoft.Azure.Cosmos.Fluent;
using Microsoft.Extensions.Logging;
using Soenneker.Utils.Retry;
using Soenneker.Cosmos.Container.Setup.Abstract;
using Soenneker.Cosmos.Database.Abstract;
using Soenneker.Extensions.Task;
using Soenneker.Extensions.ValueTask;
using Soenneker.Utils.Random;

namespace Soenneker.Cosmos.Container.Setup;

/// <inheritdoc cref="ICosmosContainerSetupUtil"/>
public sealed class CosmosContainerSetupUtil : ICosmosContainerSetupUtil
{
    private static readonly Action<ILogger, string?, double, int, Exception?> _logRetryContainer =
        LoggerMessage.Define<string?, double, int>(LogLevel.Warning, default,
            "*** CosmosContainerSetupUtil *** Failed to ensure container ({containerName}), trying again in {delay}s ... count: {retryCount}");

    private static readonly Action<ILogger, string, Exception?> _logEnsuring =
        LoggerMessage.Define<string>(LogLevel.Debug, default, "Ensuring Cosmos container ({containerName}) exists. If not, creating...",
            new LogDefineOptions { SkipEnabledCheck = true });
    private static readonly Action<ILogger, string, Exception?> _logEnsured =
        LoggerMessage.Define<string>(LogLevel.Debug, default, "Ensured container ({container})",
            new LogDefineOptions { SkipEnabledCheck = true });
    private static readonly Action<ILogger, string, Exception?> _logNoThroughput =
        LoggerMessage.Define<string>(LogLevel.Debug, default, "Using no throughput settings for Cosmos container ({containerName})",
            new LogDefineOptions { SkipEnabledCheck = true });

    private readonly ILogger<CosmosContainerSetupUtil> _logger;
    private readonly ICosmosDatabaseUtil _cosmosDatabaseUtil;
    private readonly RetryPolicy _retryPolicy;

    public CosmosContainerSetupUtil(ILogger<CosmosContainerSetupUtil> logger, ICosmosDatabaseUtil cosmosDatabaseUtil)
    {
        _logger = logger;
        _cosmosDatabaseUtil = cosmosDatabaseUtil;
        _retryPolicy = new RetryPolicy(5, Backoff.Custom(static attempt => TimeSpan.FromSeconds(Math.Pow(2, attempt))
            + TimeSpan.FromMilliseconds(RandomUtil.Next(0, 1000))))
        {
            ShouldRetry = static ex => ex is HttpRequestException or TimeoutException ||
                ex is CosmosException cosmos && (cosmos.StatusCode is HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests or
                    HttpStatusCode.InternalServerError or HttpStatusCode.ServiceUnavailable || (int) cosmos.StatusCode == 449),
            OnRetry = retry =>
            {
                _logRetryContainer(_logger, retry.Context.OperationKey, retry.Delay.TotalSeconds, retry.AttemptNumber + 1, retry.Exception);
                return default;
            }
        };
    }

    public async ValueTask<ContainerResponse?> Ensure(string containerName, CancellationToken cancellationToken = default)
    {
        Microsoft.Azure.Cosmos.Database database = await _cosmosDatabaseUtil.Get(cancellationToken)
                                                                            .NoSync();

        return await Ensure(database, containerName, cancellationToken)
            .NoSync();
    }

    public async ValueTask<ContainerResponse?> Ensure(string endpoint, string accountKey, string databaseName, string containerName,
        CancellationToken cancellationToken = default)
    {
        Microsoft.Azure.Cosmos.Database database = await _cosmosDatabaseUtil.Get(endpoint, accountKey, databaseName, cancellationToken)
                                                                            .NoSync();

        return await Ensure(database, containerName, cancellationToken)
            .NoSync();
    }

    public async ValueTask<ContainerResponse?> Ensure(Microsoft.Azure.Cosmos.Database database, string containerName,
        CancellationToken cancellationToken = default)
    {
        // These partition key paths need to match the serialized object property -exactly- (case sensitive)
        // We're going to keep these all as /partitionKey, and then identity what that value means within the C# document

        if (_logger.IsEnabled(LogLevel.Debug))
            _logEnsuring(_logger, containerName, null);

        var containerBuilder = new ContainerBuilder(database, containerName, "/partitionKey");

        // TODO: Build indexing policy here

        ContainerResponse response = await _retryPolicy.RunAsync(async token =>
        {
            ThroughputProperties? containerThroughput = GetContainerThroughput(containerName);
            return await containerBuilder.CreateIfNotExistsAsync(containerThroughput, token).NoSync();
        }, cancellationToken, operationKey: containerName).NoSync();

        if (_logger.IsEnabled(LogLevel.Debug))
            _logEnsured(_logger, containerName, null);

        return response;
    }

    private ThroughputProperties? GetContainerThroughput(string containerName)
    {
        // TODO: Make container throughput here configurable

        ThroughputProperties? properties = null;

        if (_logger.IsEnabled(LogLevel.Debug))
            _logNoThroughput(_logger, containerName, null);

        return properties;
    }
}
