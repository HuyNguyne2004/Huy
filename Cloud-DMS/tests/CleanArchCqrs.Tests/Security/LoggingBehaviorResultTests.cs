using CleanArchCqrs.Application.Common.Behaviors;
using CleanArchCqrs.Application.Common.Models;
using Microsoft.Extensions.Logging;

namespace CleanArchCqrs.Tests.Security;

public sealed class LoggingBehaviorResultTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GenericResultLogsBusinessOutcomeWithoutLoggingPrivateFailureText(bool success)
    {
        var logger = new Mock<ILogger<LoggingBehavior<object, Result<string>>>>();
        var response = success ? Result<string>.Success("value") : Result<string>.Failure("private failure text");
        var result = await new LoggingBehavior<object, Result<string>>(logger.Object)
            .Handle(new object(), _ => Task.FromResult(response), default);
        Assert.Same(response, result);
        var messages = logger.Invocations.Where(x => x.Method.Name == "Log").ToArray();
        var last = messages.Last(); Assert.Equal(success ? LogLevel.Information : LogLevel.Warning, last.Arguments[0]);
        Assert.Contains(success ? "successfully" : "business failure", last.Arguments[2]!.ToString());
        Assert.DoesNotContain("private failure text", string.Join(" ", messages.Select(x => x.Arguments[2]?.ToString())));
    }
}
