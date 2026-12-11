using System.Data;
using System.Data.Common;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Features.Quota.Queries.GetQuotaFeatureMetrics;
using CleanArchCqrs.Domain.Enums;
using CleanArchCqrs.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using MySqlConnector;

namespace CleanArchCqrs.Tests.Quota;

public class GetQuotaFeatureMetricsMySqlQueryTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Handle_CompilesWithMySqlProvider_ForEmptyAndDecidedData(bool decided, bool filtered)
    {
        var responses = new MetricsResponses(decided);
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseMySql(new MySqlConnectionStringBuilder { Server = "127.0.0.1", Database = "metrics_translation_only" }.ConnectionString,
                new MySqlServerVersion(new Version(8, 4, 0)))
            .AddInterceptors(new SuppressConnection(), responses)
            .Options;
        using var db = new AppDbContext(options, Mock.Of<IDateTimeProvider>());
        var request = filtered
            ? new GetQuotaFeatureMetricsQuery(MetricsResponses.CreatedAt.AddDays(-1), MetricsResponses.CreatedAt.AddDays(1))
            : new GetQuotaFeatureMetricsQuery(null, null);

        var result = await new GetQuotaFeatureMetricsQueryHandler(db).Handle(request, default);

        result.IsSuccess.Should().BeTrue();
        result.Value!.ApprovedCount.Should().Be(decided ? 2 : 0);
        result.Value.PendingCount.Should().Be(0);
        result.Value.FailedProvisioningAccountCount.Should().Be(0);
        if (decided) result.Value.AverageProcessingTimeHours.Should().Be(3);
        else result.Value.AverageProcessingTimeHours.Should().BeNull();
        responses.Commands.Should().HaveCount(3);
        var timestamps = responses.Commands.Single(c => !c.Contains("COUNT(", StringComparison.OrdinalIgnoreCase));
        timestamps.Should().Contain("`CreatedAt`").And.Contain("`DecidedAt`");
        if (filtered) timestamps.Should().Contain(">=").And.Contain("<=");
    }

    // Exercise real Pomelo/MySQL translation and materialization without a running server.
    // Suppression guarantees that these unit tests never open a network connection.
    private sealed class SuppressConnection : DbConnectionInterceptor
    {
        public override ValueTask<InterceptionResult> ConnectionOpeningAsync(DbConnection connection,
            ConnectionEventData eventData, InterceptionResult result, CancellationToken cancellationToken = default)
            => ValueTask.FromResult(InterceptionResult.Suppress());
    }

    private sealed class MetricsResponses(bool decided) : DbCommandInterceptor
    {
        public static readonly DateTime CreatedAt = new(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
        public List<string> Commands { get; } = new();

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            Commands.Add(command.CommandText);
            var table = new DataTable();
            if (command.CommandText.Contains("GROUP BY", StringComparison.OrdinalIgnoreCase))
            {
                table.Columns.Add("Status", typeof(string)); table.Columns.Add("Count", typeof(int));
                if (decided) table.Rows.Add(QuotaRequestStatus.Approved.ToString(), 2);
            }
            else if (command.CommandText.Contains("COUNT(", StringComparison.OrdinalIgnoreCase))
            {
                table.Columns.Add("Count", typeof(int)); table.Rows.Add(0);
            }
            else
            {
                table.Columns.Add("CreatedAt", typeof(DateTime)); table.Columns.Add("DecidedAt", typeof(DateTime));
                if (decided)
                {
                    table.Rows.Add(CreatedAt, CreatedAt.AddHours(2));
                    table.Rows.Add(CreatedAt, CreatedAt.AddHours(4));
                }
            }
            return ValueTask.FromResult(InterceptionResult<DbDataReader>.SuppressWithResult(table.CreateDataReader()));
        }
    }
}
