using CleanArchCqrs.Application.Common.Authorization;
using CleanArchCqrs.Application.Common.Exceptions;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Common.Models.Files;
using CleanArchCqrs.Application.Features.Files.AiChat.Commands;
using CleanArchCqrs.Application.Features.Files.AiChat.DTOs;
using CleanArchCqrs.Application.Features.Files.AiChat.Services;
using CleanArchCqrs.Application.Features.Files.Queries.SearchFiles;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using CleanArchCqrs.Infrastructure.Search;
using CleanArchCqrs.Infrastructure.Search.Extraction;
using FluentAssertions;
using MediatR;
using Microsoft.Extensions.Options;
using MockQueryable.Moq;
using Moq;
using System.IO.Compression;
using System.Text;

namespace CloudDms.UnitTests.Files;

public sealed class AiChatTests
{
    private static readonly Guid TenantId = Guid.NewGuid();
    private static readonly Guid UserId = Guid.NewGuid();
    private static readonly Guid SessionId = Guid.NewGuid();
    private static readonly FileAccessContext AccessContext = new(new ActorIdentity(UserId, SessionId), TenantId);

    private static AuthorizationStamp MakeStamp(Guid fileId) => new(
        "gen",
        "file.read",
        SessionId,
        1,
        1,
        Array.Empty<ScopeVersionStamp>(),
        new AuthorizationTarget("file", fileId),
        1);

    private sealed class TestConfig : IAiChatContextConfig
    {
        public string Model => "qwen2.5:3b";
        public int MaxFilesPerNotebook => 20;
        public int MaxContextChunks => 8;
        public int MaxHistoryTurns => 6;
        public int MaxMessageLength => 2000;
        public int MaxTotalPromptChars => 24000;
    }

    private static (NotebookContextRetriever Retriever, Mock<IApplicationDbContext> Db, Mock<IFileAccessService> Access, Mock<IFileAclQuery> Acl) CreateRetriever()
    {
        var db = new Mock<IApplicationDbContext>();
        var access = new Mock<IFileAccessService>();
        var acl = new Mock<IFileAclQuery>();
        var emb = new Mock<IEmbeddingService>();
        var vec = new Mock<IVectorSearchService>();
        var retriever = new NotebookContextRetriever(db.Object, access.Object, acl.Object, emb.Object, vec.Object, new TestConfig());
        return (retriever, db, access, acl);
    }

    [Fact]
    public async Task RetrieveAsync_BlocksNonCleanFile_With403AiFileNotClean()
    {
        var (retriever, _, access, acl) = CreateRetriever();
        var fileId = Guid.NewGuid();

        access.Setup(a => a.CheckManyCleanOnlyAsync(AccessContext, It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Dictionary<Guid, FileAccessGrant>());

        var readableFiles = new List<FileEntry>
        {
            new() { Id = fileId, TenantId = TenantId, Name = "pending.pdf", ScanStatus = "Pending" }
        }.AsQueryable().BuildMockDbSet().Object;

        acl.Setup(q => q.ReadScopeAsync(AccessContext, It.IsAny<DateTimeOffset>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(readableFiles);

        var sources = new[] { new AiChatNotebookFile { TenantId = TenantId, FileId = fileId, TargetMemberKey = Guid.Empty } };

        var act = async () => await retriever.RetrieveAsync(AccessContext, sources, "Tóm tắt", CancellationToken.None);

        var ex = await act.Should().ThrowAsync<AiChatException>();
        ex.Which.StatusCode.Should().Be(403);
        ex.Which.Code.Should().Be("AI_FILE_NOT_CLEAN");
    }

    [Fact]
    public async Task RetrieveAsync_Throws409_WhenIndexNotReady()
    {
        var (retriever, db, access, _) = CreateRetriever();
        var fileId = Guid.NewGuid();

        access.Setup(a => a.CheckManyCleanOnlyAsync(AccessContext, It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Dictionary<Guid, FileAccessGrant>
            {
                [fileId] = new(fileId, 1, 1, MakeStamp(fileId))
            });

        var fileEntries = new List<FileEntry>
        {
            new() { Id = fileId, TenantId = TenantId, Name = "doc.pdf", ScanStatus = "Clean", DocumentVersion = 1, ActiveSearchGenerationId = null }
        }.AsQueryable().BuildMockDbSet();
        db.Setup(d => d.FileEntries).Returns(fileEntries.Object);

        var sources = new[] { new AiChatNotebookFile { TenantId = TenantId, FileId = fileId, TargetMemberKey = Guid.Empty } };

        var act = async () => await retriever.RetrieveAsync(AccessContext, sources, "Tóm tắt", CancellationToken.None);

        var ex = await act.Should().ThrowAsync<AiChatException>();
        ex.Which.StatusCode.Should().Be(409);
        ex.Which.Code.Should().Be("AI_FILE_INDEX_NOT_READY");
    }

    [Fact]
    public async Task RetrieveAsync_Throws422_WhenChunksEmpty()
    {
        var (retriever, db, access, _) = CreateRetriever();
        var fileId = Guid.NewGuid();
        var genId = Guid.NewGuid();

        access.Setup(a => a.CheckManyCleanOnlyAsync(AccessContext, It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Dictionary<Guid, FileAccessGrant>
            {
                [fileId] = new(fileId, 1, 1, MakeStamp(fileId))
            });

        var fileEntries = new List<FileEntry>
        {
            new() { Id = fileId, TenantId = TenantId, Name = "scan.pdf", ScanStatus = "Clean", DocumentVersion = 1, ActiveSearchGenerationId = genId }
        }.AsQueryable().BuildMockDbSet();
        db.Setup(d => d.FileEntries).Returns(fileEntries.Object);

        var gens = new List<FileSearchGeneration>
        {
            new() { Id = genId, TenantId = TenantId, FileId = fileId, DocumentVersion = 1, ModelVersion = SearchPolicy.Model, Status = FileSearchStatus.Ready }
        }.AsQueryable().BuildMockDbSet();
        db.Setup(d => d.FileSearchGenerations).Returns(gens.Object);

        var chunks = new List<FileTextChunk>().AsQueryable().BuildMockDbSet();
        db.Setup(d => d.FileTextChunks).Returns(chunks.Object);

        var sources = new[] { new AiChatNotebookFile { TenantId = TenantId, FileId = fileId, TargetMemberKey = Guid.Empty } };

        var act = async () => await retriever.RetrieveAsync(AccessContext, sources, "Nội dung?", CancellationToken.None);

        var ex = await act.Should().ThrowAsync<AiChatException>();
        ex.Which.StatusCode.Should().Be(422);
        ex.Which.Code.Should().Be("AI_NO_EXTRACTABLE_TEXT");
    }

    [Fact]
    public async Task RetrieveAsync_FiltersArchiveMemberByLocation_AndPrependsMetadata()
    {
        var (retriever, db, access, _) = CreateRetriever();
        var fileId = Guid.NewGuid();
        var genId = Guid.NewGuid();
        var memberId = Guid.NewGuid();

        access.Setup(a => a.CheckManyCleanOnlyAsync(AccessContext, It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Dictionary<Guid, FileAccessGrant>
            {
                [fileId] = new(fileId, 1, 1, MakeStamp(fileId))
            });

        var fileEntries = new List<FileEntry>
        {
            new()
            {
                Id = fileId, TenantId = TenantId, Name = "bundle.zip", ArchiveKind = "folder",
                ScanStatus = "Clean", DocumentVersion = 1, ActiveSearchGenerationId = genId,
                Metadata = new FileMetadata { Title = "Báo cáo Q4", Author = "Phòng Tài chính" }
            }
        }.AsQueryable().BuildMockDbSet();
        db.Setup(d => d.FileEntries).Returns(fileEntries.Object);

        var gens = new List<FileSearchGeneration>
        {
            new() { Id = genId, TenantId = TenantId, FileId = fileId, DocumentVersion = 1, ModelVersion = SearchPolicy.Model, Status = FileSearchStatus.Ready }
        }.AsQueryable().BuildMockDbSet();
        db.Setup(d => d.FileSearchGenerations).Returns(gens.Object);

        var members = new List<ArchiveMember>
        {
            new() { Id = memberId, TenantId = TenantId, PackageFileId = fileId, Path = "docs/hop-dong.pdf", Name = "hop-dong.pdf" }
        }.AsQueryable().BuildMockDbSet();
        db.Setup(d => d.ArchiveMembers).Returns(members.Object);

        var chunks = new List<FileTextChunk>
        {
            new() { Id = Guid.NewGuid(), TenantId = TenantId, GenerationId = genId, Ordinal = 0, Location = "docs/hop-dong.pdf#page:1", Text = "Điều 1: Thời hạn hợp đồng 12 tháng." },
            new() { Id = Guid.NewGuid(), TenantId = TenantId, GenerationId = genId, Ordinal = 1, Location = "docs/other.pdf#page:1", Text = "Tài liệu khác không được chọn." }
        }.AsQueryable().BuildMockDbSet();
        db.Setup(d => d.FileTextChunks).Returns(chunks.Object);

        var sources = new[] { new AiChatNotebookFile { TenantId = TenantId, FileId = fileId, ArchiveMemberId = memberId, TargetMemberKey = memberId } };

        var result = await retriever.RetrieveAsync(AccessContext, sources, "Thời hạn hợp đồng?", CancellationToken.None);

        result.Chunks.Should().HaveCount(1);
        result.Chunks[0].Content.Should().Contain("Điều 1: Thời hạn hợp đồng 12 tháng.");
        result.Chunks[0].Content.Should().Contain("[Metadata Title: Báo cáo Q4]");
        result.Chunks[0].Content.Should().NotContain("Tài liệu khác không được chọn.");
    }

    [Fact]
    public async Task RetrieveAsync_UsesHybridVectorAndKeywordExpression_WhenTotalChunksExceedMaxContextChunks()
    {
        var db = new Mock<IApplicationDbContext>();
        var access = new Mock<IFileAccessService>();
        var acl = new Mock<IFileAclQuery>();
        var emb = new Mock<IEmbeddingService>();
        var vec = new Mock<IVectorSearchService>();
        var retriever = new NotebookContextRetriever(db.Object, access.Object, acl.Object, emb.Object, vec.Object, new TestConfig());

        var fileId = Guid.NewGuid();
        var genId = Guid.NewGuid();

        access.Setup(a => a.CheckManyCleanOnlyAsync(AccessContext, It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Dictionary<Guid, FileAccessGrant>
            {
                [fileId] = new(fileId, 1, 1, MakeStamp(fileId))
            });

        var fileEntries = new List<FileEntry>
        {
            new() { Id = fileId, TenantId = TenantId, Name = "long-report.docx", ScanStatus = "Clean", DocumentVersion = 1, ActiveSearchGenerationId = genId }
        }.AsQueryable().BuildMockDbSet();
        db.Setup(d => d.FileEntries).Returns(fileEntries.Object);

        var gens = new List<FileSearchGeneration>
        {
            new() { Id = genId, TenantId = TenantId, FileId = fileId, DocumentVersion = 1, ModelVersion = SearchPolicy.Model, Status = FileSearchStatus.Ready }
        }.AsQueryable().BuildMockDbSet();
        db.Setup(d => d.FileSearchGenerations).Returns(gens.Object);

        var chunkList = Enumerable.Range(0, 12)
            .Select(i => new FileTextChunk
            {
                Id = Guid.NewGuid(),
                TenantId = TenantId,
                GenerationId = genId,
                Ordinal = i,
                Location = $"paragraph:{i + 1}",
                Text = i == 10 ? "Kiến trúc dự án sử dụng Qdrant và Ollama." : $"Đoạn văn thứ {i}."
            })
            .ToList();
        var chunks = chunkList.AsQueryable().BuildMockDbSet();
        db.Setup(d => d.FileTextChunks).Returns(chunks.Object);

        emb.Setup(e => e.EmbedQueryAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new EmbeddingResult(new float[384], SearchPolicy.Model));
        vec.Setup(v => v.SearchAsync(AccessContext, It.IsAny<SearchRequest>(), It.IsAny<float[]>(), 200, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SearchBranchResult(
                [new SearchCandidate(fileId, 1, genId, 10, 0.95, "semantic", SearchPolicy.Model)],
                false));

        var sources = new[] { new AiChatNotebookFile { TenantId = TenantId, FileId = fileId, TargetMemberKey = Guid.Empty } };
        var result = await retriever.RetrieveAsync(AccessContext, sources, "Kiến trúc Qdrant là gì?", CancellationToken.None);

        result.Chunks.Should().HaveCountLessOrEqualTo(8);
        result.Chunks.Should().Contain(c => c.ChunkOrdinal == 10 && c.Content.Contains("Qdrant và Ollama"));
    }

    [Fact]
    public async Task AddNotebookSources_RejectsFolderArchiveWithoutMemberId()
    {
        var db = new Mock<IApplicationDbContext>();
        var resolver = new Mock<IFileAccessContextResolver>();
        var access = new Mock<IFileAccessService>();
        var acl = new Mock<IFileAclQuery>();
        var mediator = new Mock<IMediator>();

        var notebookId = Guid.NewGuid();
        var fileId = Guid.NewGuid();

        resolver.Setup(r => r.ResolveContextAsync(It.IsAny<CancellationToken>())).ReturnsAsync(AccessContext);

        var notebooks = new List<AiChatNotebook>
        {
            new() { Id = notebookId, TenantId = TenantId, UserId = UserId, Name = "Test" }
        }.AsQueryable().BuildMockDbSet();
        db.Setup(d => d.AiChatNotebooks).Returns(notebooks.Object);

        var nbFiles = new List<AiChatNotebookFile>().AsQueryable().BuildMockDbSet();
        db.Setup(d => d.AiChatNotebookFiles).Returns(nbFiles.Object);

        access.Setup(a => a.CheckManyCleanOnlyAsync(AccessContext, It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Dictionary<Guid, FileAccessGrant>
            {
                [fileId] = new(fileId, 1, 1, MakeStamp(fileId))
            });

        var fileEntries = new List<FileEntry>
        {
            new() { Id = fileId, TenantId = TenantId, Name = "folder.zip", ArchiveKind = "folder", ScanStatus = "Clean" }
        }.AsQueryable().BuildMockDbSet();
        db.Setup(d => d.FileEntries).Returns(fileEntries.Object);

        var handler = new AddNotebookSourcesCommandHandler(db.Object, resolver.Object, access.Object, acl.Object, new TestConfig(), mediator.Object);

        var act = async () => await handler.Handle(
            new AddNotebookSourcesCommand(notebookId, [new AiNotebookSourceInput(fileId, null)]),
            CancellationToken.None);

        var ex = await act.Should().ThrowAsync<AiChatException>();
        ex.Which.StatusCode.Should().Be(400);
        ex.Which.Code.Should().Be("AI_ARCHIVE_MEMBER_REQUIRED");
    }

    [Fact]
    public async Task RetrieveAsync_ExpandsHeadingNeighborWindow_AndDeprioritizesTocLines()
    {
        var db = new Mock<IApplicationDbContext>();
        var access = new Mock<IFileAccessService>();
        var acl = new Mock<IFileAclQuery>();
        var emb = new Mock<IEmbeddingService>();
        var vec = new Mock<IVectorSearchService>();
        var retriever = new NotebookContextRetriever(db.Object, access.Object, acl.Object, emb.Object, vec.Object, new TestConfig());

        var fileId = Guid.NewGuid();
        var genId = Guid.NewGuid();

        access.Setup(a => a.CheckManyCleanOnlyAsync(AccessContext, It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Dictionary<Guid, FileAccessGrant>
            {
                [fileId] = new(fileId, 1, 1, MakeStamp(fileId))
            });

        var fileEntries = new List<FileEntry>
        {
            new() { Id = fileId, TenantId = TenantId, Name = "Report-1.docx", ScanStatus = "Clean", DocumentVersion = 1, ActiveSearchGenerationId = genId }
        }.AsQueryable().BuildMockDbSet();
        db.Setup(d => d.FileEntries).Returns(fileEntries.Object);

        var gens = new List<FileSearchGeneration>
        {
            new() { Id = genId, TenantId = TenantId, FileId = fileId, DocumentVersion = 1, ModelVersion = SearchPolicy.Model, Status = FileSearchStatus.Ready }
        }.AsQueryable().BuildMockDbSet();
        db.Setup(d => d.FileSearchGenerations).Returns(gens.Object);

        var chunkList = new List<FileTextChunk>();
        for (var i = 0; i < 50; i++)
        {
            var text = i switch
            {
                0 => "CAPSTONE PROJECT REPORT",
                3 => "Table of Contents",
                5 => "I. Project Overview4",
                6 => "2. Project Purpose4",
                38 => "I. Project Overview",
                39 => "1. Project Information",
                40 => "English name: Cloud-Based Document Management System",
                41 => "Vietnamese name: Hệ thống lưu trữ tài liệu",
                45 => "2. Project Purpose",
                46 => "The purpose of this project is to develop Cloud DMS for multi-tenant governance.",
                _ => $"Additional detail paragraph {i} with substantive documentation."
            };
            chunkList.Add(new FileTextChunk
            {
                Id = Guid.NewGuid(),
                TenantId = TenantId,
                GenerationId = genId,
                Ordinal = i,
                Location = $"paragraph:{i + 1}",
                Text = text
            });
        }
        var chunks = chunkList.AsQueryable().BuildMockDbSet();
        db.Setup(d => d.FileTextChunks).Returns(chunks.Object);

        emb.Setup(e => e.EmbedQueryAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new EmbeddingResult(new float[384], SearchPolicy.Model));
        vec.Setup(v => v.SearchAsync(AccessContext, It.IsAny<SearchRequest>(), It.IsAny<float[]>(), 200, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SearchBranchResult(
                [
                    new SearchCandidate(fileId, 1, genId, 5, 0.90, "semantic", SearchPolicy.Model),
                    new SearchCandidate(fileId, 1, genId, 38, 0.88, "semantic", SearchPolicy.Model)
                ],
                false));

        var sources = new[] { new AiChatNotebookFile { TenantId = TenantId, FileId = fileId, TargetMemberKey = Guid.Empty } };
        var result = await retriever.RetrieveAsync(AccessContext, sources, "nội dung Project Overview là gì", CancellationToken.None);

        result.Chunks.Should().Contain(c => c.Content.Contains("Cloud-Based Document Management System")
            && c.Content.Contains("multi-tenant governance"));
    }

    [Fact]
    public async Task RetrieveAsync_UsesUniformSampling_OnSummaryQueries()
    {
        var db = new Mock<IApplicationDbContext>();
        var access = new Mock<IFileAccessService>();
        var acl = new Mock<IFileAclQuery>();
        var emb = new Mock<IEmbeddingService>();
        var vec = new Mock<IVectorSearchService>();
        var retriever = new NotebookContextRetriever(db.Object, access.Object, acl.Object, emb.Object, vec.Object, new TestConfig());

        var fileId = Guid.NewGuid();
        var genId = Guid.NewGuid();

        access.Setup(a => a.CheckManyCleanOnlyAsync(AccessContext, It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Dictionary<Guid, FileAccessGrant>
            {
                [fileId] = new(fileId, 1, 1, MakeStamp(fileId))
            });

        var fileEntries = new List<FileEntry>
        {
            new() { Id = fileId, TenantId = TenantId, Name = "LongDoc.docx", ScanStatus = "Clean", DocumentVersion = 1, ActiveSearchGenerationId = genId }
        }.AsQueryable().BuildMockDbSet();
        db.Setup(d => d.FileEntries).Returns(fileEntries.Object);

        var gens = new List<FileSearchGeneration>
        {
            new() { Id = genId, TenantId = TenantId, FileId = fileId, DocumentVersion = 1, ModelVersion = SearchPolicy.Model, Status = FileSearchStatus.Ready }
        }.AsQueryable().BuildMockDbSet();
        db.Setup(d => d.FileSearchGenerations).Returns(gens.Object);

        var chunkList = Enumerable.Range(0, 40)
            .Select(i => new FileTextChunk
            {
                Id = Guid.NewGuid(),
                TenantId = TenantId,
                GenerationId = genId,
                Ordinal = i,
                Location = $"paragraph:{i + 1}",
                Text = i < 4 ? $"Section {i} Summary{i + 1}" : $"Body section {i}: Core architecture details and implementation milestones."
            })
            .ToList();
        var chunks = chunkList.AsQueryable().BuildMockDbSet();
        db.Setup(d => d.FileTextChunks).Returns(chunks.Object);

        emb.Setup(e => e.EmbedQueryAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new EmbeddingResult(new float[384], SearchPolicy.Model));
        vec.Setup(v => v.SearchAsync(AccessContext, It.IsAny<SearchRequest>(), It.IsAny<float[]>(), 200, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SearchBranchResult(
                [new SearchCandidate(fileId, 1, genId, 1, 0.80, "semantic", SearchPolicy.Model)],
                false));

        var sources = new[] { new AiChatNotebookFile { TenantId = TenantId, FileId = fileId, TargetMemberKey = Guid.Empty } };
        var result = await retriever.RetrieveAsync(AccessContext, sources, "tóm tắt tài liệu", CancellationToken.None);

        result.Chunks.Should().Contain(c => c.Content.Contains("Core architecture details"));
        result.Chunks.Should().Contain(c => c.ChunkOrdinal >= 15);
    }

    [Fact]
    public async Task FileTextExtractor_MergesShortDocxParagraphsIntoSemanticBlocks()
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            static void WriteEntry(ZipArchive z, string name, string body)
            {
                var e = z.CreateEntry(name);
                using var w = new StreamWriter(e.Open(), Encoding.UTF8);
                w.Write(body);
            }

            WriteEntry(zip, "[Content_Types].xml",
                """<?xml version="1.0" encoding="UTF-8"?><Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types"><Default Extension="xml" ContentType="application/xml"/></Types>""");
            WriteEntry(zip, "word/document.xml",
                """
                <?xml version="1.0" encoding="UTF-8"?>
                <w:document xmlns:w="http://schemas.openxmlformats.org/wordprocessingml/2006/main">
                  <w:body>
                    <w:p><w:r><w:t>I. Project Overview</w:t></w:r></w:p>
                    <w:p><w:r><w:t>English name: Cloud DMS</w:t></w:r></w:p>
                    <w:p><w:r><w:t>Purpose: Multi-tenant storage system.</w:t></w:r></w:p>
                  </w:body>
                </w:document>
                """);
        }

        ms.Position = 0;
        var extractor = new FileTextExtractor(Options.Create(new DocumentIndexOptions()));
        var extracted = await extractor.ExtractAsync(ms, "sample.docx", CancellationToken.None);

        extracted.Sections.Should().HaveCount(1);
        extracted.Sections[0].Location.Should().Be("paragraph:1-3");
        extracted.Sections[0].Text.Should().Contain("I. Project Overview");
        extracted.Sections[0].Text.Should().Contain("Multi-tenant storage system.");
    }
}
