using System.Text.Json;
using CleanArchCqrs.Application.Common.Authorization;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Application.Features.DocumentSubmission.Commands.CompleteDocumentSubmission;
using CleanArchCqrs.Application.Features.DocumentSubmission.Commands.UploadDocumentWithMetadata;
using CleanArchCqrs.Application.Features.DocumentSubmission.DTOs;
using CleanArchCqrs.Application.Features.Files.Commands.BeginMultipartUpload;
using CleanArchCqrs.Application.Features.Files.Commands.PermanentDeleteFile;
using CleanArchCqrs.Application.Features.Files.Commands.UploadFile;
using CleanArchCqrs.Application.Features.Files.DTOs;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using CleanArchCqrs.Tests.Common;
using FluentAssertions;
using MediatR;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace CleanArchCqrs.Tests.Files;

public class DocumentSubmissionConflictTests
{
    [Fact]
    public async Task UploadDocumentWithMetadata_WhenReplaceFileIdSet_UpdatesExistingMetadataAndPassesReplaceFileId()
    {
        using var db = TestDbContextFactory.Create();
        var tenantId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var fileId = Guid.NewGuid();
        var folderId = Guid.NewGuid();

        var user = new User(tenantId, null, "emp@acme.com", "Nguyen", "An", null) { Id = userId };
        db.Users.Add(user);
        db.FileEntries.Add(new FileEntry
        {
            Id = fileId,
            TenantId = tenantId,
            OwnerId = userId,
            FolderId = folderId,
            Name = "spec.pdf",
            StorageKey = "old-key",
            ContentType = "application/pdf",
            SizeBytes = 100,
            DriveKind = DriveKind.Personal,
            DriveOwnerId = userId
        });
        var existingMetadataId = Guid.NewGuid();
        db.FileMetadatas.Add(new FileMetadata
        {
            Id = existingMetadataId,
            FileEntryId = fileId,
            Author = "Old Author",
            Title = "Old Title",
            IssueYear = 2024
        });
        await db.SaveChangesAsync();

        var currentUserMock = new Mock<ICurrentUserService>();
        currentUserMock.Setup(x => x.UserId).Returns(userId);
        currentUserMock.Setup(x => x.Email).Returns("emp@acme.com");

        UploadFileCommand? capturedUpload = null;
        var mediatorMock = new Mock<IMediator>();
        mediatorMock
            .Setup(m => m.Send(It.IsAny<UploadFileCommand>(), It.IsAny<CancellationToken>()))
            .Callback<IRequest<Result<FileEntryDto>>, CancellationToken>((req, _) => capturedUpload = (UploadFileCommand)req)
            .ReturnsAsync(Result<FileEntryDto>.Success(new FileEntryDto(
                fileId, tenantId, userId, "Nguyen An", folderId, "spec.pdf",
                "new-key", "application/pdf", 250, "hash", "Pending",
                Guid.Empty, "MinIO Buffer", "MinIO", DateTime.UtcNow)));

        var handler = new UploadDocumentWithMetadataCommandHandler(
            mediatorMock.Object,
            db,
            currentUserMock.Object,
            NullLogger<UploadDocumentWithMetadataCommandHandler>.Instance);

        using var stream = new MemoryStream(new byte[250]);
        var result = await handler.Handle(new UploadDocumentWithMetadataCommand
        {
            FileStream = stream,
            FileName = "spec.pdf",
            ContentType = "application/pdf",
            FileSize = 250,
            Title = "Updated Title",
            OtherTitle = "v2",
            IssueYear = 2026,
            IssueMonth = 12,
            IssueDay = 8,
            Keywords = "updated",
            Abstract = "new abstract",
            Description = "new desc",
            RetentionDays = 60,
            FolderId = folderId,
            ReplaceFileId = fileId,
            Drive = DriveKind.Personal
        }, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        capturedUpload.Should().NotBeNull();
        capturedUpload!.ReplaceFileId.Should().Be(fileId);

        db.FileMetadatas.Count(m => m.FileEntryId == fileId).Should().Be(1);
        var updatedMeta = db.FileMetadatas.Single(m => m.FileEntryId == fileId);
        updatedMeta.Id.Should().Be(existingMetadataId);
        updatedMeta.Title.Should().Be("Updated Title");
        updatedMeta.OtherTitle.Should().Be("v2");
        updatedMeta.IssueYear.Should().Be(2026);
        updatedMeta.Author.Should().Be("Nguyen An");
        mediatorMock.Verify(m => m.Send(It.IsAny<PermanentDeleteFileCommand>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task CompleteDocumentSubmission_WhenReplacingExistingFile_UpdatesExistingMetadataInsteadOfInsertingDuplicate()
    {
        using var db = TestDbContextFactory.Create();
        var tenantId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var fileId = Guid.NewGuid();
        var sessionId = Guid.NewGuid();

        db.FileEntries.Add(new FileEntry
        {
            Id = fileId,
            TenantId = tenantId,
            OwnerId = userId,
            Name = "large.pdf",
            StorageKey = "key-v2",
            ContentType = "application/pdf",
            SizeBytes = 500,
            DocumentVersion = 2,
            DriveKind = DriveKind.Personal,
            DriveOwnerId = userId
        });
        var metaId = Guid.NewGuid();
        db.FileMetadatas.Add(new FileMetadata
        {
            Id = metaId,
            FileEntryId = fileId,
            Author = "Author 1",
            Title = "Title v1",
            IssueYear = 2025
        });

        var pendingMetadata = new DocumentMetadataDto(
            Title: "Title v2",
            OtherTitle: "Second",
            IssueYear: 2026,
            IssueMonth: 12,
            IssueDay: 8,
            Author: "Author 2",
            Keywords: "k1",
            Abstract: "abs",
            Description: "desc",
            RetentionDays: 90,
            FolderId: null);

        db.FileUploadSessions.Add(new FileUploadSession
        {
            Id = sessionId,
            TenantId = tenantId,
            FileId = fileId,
            UserId = userId,
            QuotaUserId = userId,
            DocumentVersion = 2,
            PreviousDocumentVersion = 1,
            FileName = "large.pdf",
            PendingMetadataJson = JsonSerializer.Serialize(pendingMetadata)
        });
        await db.SaveChangesAsync();

        var currentUserMock = new Mock<ICurrentUserService>();
        currentUserMock.Setup(x => x.UserId).Returns(userId);

        var mediatorMock = new Mock<IMediator>();
        mediatorMock
            .Setup(m => m.Send(It.IsAny<CompleteMultipartUploadCommand>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new MultipartCompletionDto(
                fileId,
                2,
                new MutationReceipt(Guid.NewGuid(), 1, AuthorizationOperationStatus.Applied)));

        var handler = new CompleteDocumentSubmissionCommandHandler(
            mediatorMock.Object,
            db,
            currentUserMock.Object,
            NullLogger<CompleteDocumentSubmissionCommandHandler>.Instance);

        var result = await handler.Handle(new CompleteDocumentSubmissionCommand(sessionId), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        db.FileMetadatas.Count(m => m.FileEntryId == fileId).Should().Be(1);
        var meta = db.FileMetadatas.Single(m => m.FileEntryId == fileId);
        meta.Id.Should().Be(metaId);
        meta.Title.Should().Be("Title v2");
        meta.Author.Should().Be("Author 2");
        mediatorMock.Verify(m => m.Send(It.IsAny<PermanentDeleteFileCommand>(), It.IsAny<CancellationToken>()), Times.Never);
    }
}
