using CleanArchCqrs.Application.Features.DocumentSubmission.Commands.UpdateFileRetention;
using CleanArchCqrs.Application.Features.Files.Archives;
using CleanArchCqrs.Application.Features.Files.Commands.UploadFile;
using CleanArchCqrs.Application.Features.Files.Retention;
using CleanArchCqrs.Domain.Entities;
using Xunit;

namespace CloudDms.UnitTests.Files;

public sealed class FileRetentionLifecycleTests
{
    [Fact]
    public void FileEntry_ShouldHaveRetentionProperties()
    {
        var file = new FileEntry();

        var expiresAtProp = typeof(FileEntry).GetProperty("ExpiresAt");
        var warningSentProp = typeof(FileEntry).GetProperty("ExpiryWarningSentAt");

        Assert.NotNull(expiresAtProp);
        Assert.NotNull(warningSentProp);
        Assert.Equal(typeof(DateTimeOffset?), expiresAtProp.PropertyType);
        Assert.Equal(typeof(DateTimeOffset?), warningSentProp.PropertyType);

        Assert.Null(file.ExpiresAt);
        Assert.Null(file.ExpiryWarningSentAt);
    }

    [Fact]
    public void Department_ShouldNotExposeRetentionDaysProperty()
    {
        var prop = typeof(Department).GetProperty("RetentionDays");
        Assert.Null(prop);
    }

    [Fact]
    public void FileUploadSession_ShouldHaveNullableRetentionDaysProperty()
    {
        var session = new FileUploadSession();
        var prop = typeof(FileUploadSession).GetProperty("RetentionDays");

        Assert.NotNull(prop);
        Assert.Equal(typeof(int?), prop.PropertyType);
        Assert.Null(session.RetentionDays);

        session.RetentionDays = 90;
        Assert.Equal(90, session.RetentionDays);
    }

    [Theory]
    [InlineData(null, 30)]
    [InlineData(0, 30)]
    [InlineData(-5, 30)]
    [InlineData(7, 7)]
    [InlineData(365, 365)]
    public void FileRetentionPolicy_ResolveDays_UsesRequestedOrFallback30(int? requested, int expected)
    {
        Assert.Equal(expected, FileRetentionPolicy.ResolveDays(requested, null));
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData(1, true)]
    [InlineData(30, true)]
    [InlineData(3650, true)]
    [InlineData(0, false)]
    [InlineData(-1, false)]
    [InlineData(3651, false)]
    public void UploadFileCommandValidator_ValidatesRetentionDaysBounds(int? days, bool expectedValid)
    {
        var validator = new UploadFileCommandValidator();
        var command = new UploadFileCommand
        {
            FileStream = new MemoryStream(new byte[] { 1 }),
            FileName = "doc.pdf",
            ContentType = "application/pdf",
            FileSize = 1,
            RetentionDays = days
        };

        var result = validator.Validate(command);

        Assert.Equal(expectedValid, result.IsValid);
        if (!expectedValid)
        {
            Assert.Contains(result.Errors, e => e.PropertyName == nameof(UploadFileCommand.RetentionDays));
        }
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData(1, true)]
    [InlineData(3650, true)]
    [InlineData(0, false)]
    [InlineData(3651, false)]
    public void FileRetentionPolicy_IsValidRetentionDays_Enforces1To3650Bounds(int? days, bool expectedValid)
    {
        var isValid = !days.HasValue || FileRetentionPolicy.IsValidRetentionDays(days.Value);
        Assert.Equal(expectedValid, isValid);
    }

    [Fact]
    public void UpdateFileRetentionCommandValidator_ValidatesBoundsAndMutualExclusivity()
    {
        var validator = new UpdateFileRetentionCommandValidator();
        var fileId = Guid.NewGuid();

        Assert.True(validator.Validate(new UpdateFileRetentionCommand(fileId, RetentionDays: 7)).IsValid);
        Assert.True(validator.Validate(new UpdateFileRetentionCommand(fileId, NewExpiresAt: DateTimeOffset.UtcNow.AddDays(10))).IsValid);

        Assert.False(validator.Validate(new UpdateFileRetentionCommand(fileId)).IsValid);
        Assert.False(validator.Validate(new UpdateFileRetentionCommand(fileId, RetentionDays: 0)).IsValid);
        Assert.False(validator.Validate(new UpdateFileRetentionCommand(fileId, RetentionDays: 3651)).IsValid);
        Assert.False(validator.Validate(new UpdateFileRetentionCommand(fileId, NewExpiresAt: DateTimeOffset.UtcNow.AddMinutes(-5))).IsValid);
        Assert.False(validator.Validate(new UpdateFileRetentionCommand(fileId, RetentionDays: 30, NewExpiresAt: DateTimeOffset.UtcNow.AddDays(30))).IsValid);
    }
}
