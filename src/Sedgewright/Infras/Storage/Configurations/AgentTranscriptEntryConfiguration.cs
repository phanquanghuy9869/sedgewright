using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Sedgewright.Entities;

namespace Sedgewright.Infras.Storage.Configurations;

/// <summary>
/// Configures persisted agent transcript entries.
/// </summary>
public sealed class AgentTranscriptEntryConfiguration : IEntityTypeConfiguration<AgentTranscriptEntry>
{
    public void Configure(EntityTypeBuilder<AgentTranscriptEntry> entity)
    {
        entity.ToTable("AgentTranscriptEntries");
        entity.HasKey(entry => entry.Id);
        entity.Property(entry => entry.Id).ValueGeneratedOnAdd();
        entity.Property(entry => entry.RunId).IsRequired();
        entity.Property(entry => entry.SequenceNumber).IsRequired();
        entity.Property(entry => entry.EntryKind)
            .HasConversion<string>()
            .IsRequired()
            .HasMaxLength(16);
        entity.Property(entry => entry.TimestampUtc).IsRequired();
        entity.Property(entry => entry.Content);
        entity.Property(entry => entry.AuthorLabel).HasMaxLength(256);
        entity.Property(entry => entry.ActivityJson);

        entity.HasOne(entry => entry.AgentSessionRecord)
            .WithMany(session => session.TranscriptEntries)
            .HasForeignKey(entry => entry.AgentSessionRecordId)
            .OnDelete(DeleteBehavior.Cascade);

        entity.HasIndex(entry => new { entry.AgentSessionRecordId, entry.Id });
        entity.HasIndex(entry => new { entry.AgentSessionRecordId, entry.RunId, entry.SequenceNumber })
            .IsUnique();
    }
}
