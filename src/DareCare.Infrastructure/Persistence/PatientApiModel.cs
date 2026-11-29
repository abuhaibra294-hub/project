using DareCare.Domain.Entities;
using DareCare.Infrastructure.Identity;
using Microsoft.EntityFrameworkCore;

namespace DareCare.Infrastructure.Persistence;

public sealed partial class DareCareDbContext
{
    public DbSet<PatientFamilyMember> PatientFamilyMembers => Set<PatientFamilyMember>();
    public DbSet<PatientCareRequest> PatientCareRequests => Set<PatientCareRequest>();
    public DbSet<CareConversation> CareConversations => Set<CareConversation>();
    public DbSet<CareMessage> CareMessages => Set<CareMessage>();
    public DbSet<CareMessageAttachment> CareMessageAttachments => Set<CareMessageAttachment>();
    public DbSet<PatientNotificationPreference> PatientNotificationPreferences => Set<PatientNotificationPreference>();
    public DbSet<PatientPushDevice> PatientPushDevices => Set<PatientPushDevice>();
    public DbSet<CarePost> CarePosts => Set<CarePost>();

    private static void ConfigurePatientApi(ModelBuilder model)
    {
        model.Entity<PatientFamilyMember>(entity =>
        {
            entity.Property(m => m.FullName).HasMaxLength(160);
            entity.Property(m => m.Relationship).HasMaxLength(32);
            entity.Property(m => m.CareNotes).HasMaxLength(1000);
            entity.HasOne<ApplicationUser>().WithMany().HasForeignKey(m => m.PatientUserId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        model.Entity<Booking>(entity =>
        {
            entity.Property(b => b.RecipientFullName).HasMaxLength(160);
            entity.Property(b => b.RecipientRelationship).HasMaxLength(32);
            entity.Property(b => b.CareNotes).HasMaxLength(1000);
            entity.HasOne<PatientFamilyMember>().WithMany().HasForeignKey(b => b.FamilyMemberId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        model.Entity<PatientAddress>().Property(a => a.BuildingDetails).HasMaxLength(300);
        model.Entity<SupportTicket>().HasOne<Booking>().WithMany().HasForeignKey(t => t.BookingId)
            .OnDelete(DeleteBehavior.Restrict);
        model.Entity<NurseReview>().Property(r => r.TestimonialText).HasMaxLength(500);

        model.Entity<PatientCareRequest>(entity =>
        {
            entity.Property(r => r.City).HasMaxLength(120);
            entity.Property(r => r.Description).HasMaxLength(1000);
            entity.HasOne<ApplicationUser>().WithMany().HasForeignKey(r => r.PatientUserId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<CareService>().WithMany().HasForeignKey(r => r.ServiceId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        model.Entity<CareConversation>(entity =>
        {
            entity.HasIndex(c => new { c.PatientUserId, c.NurseProfileId })
                .IsUnique().HasFilter("[BookingId] IS NULL");
            entity.HasIndex(c => new { c.PatientUserId, c.NurseProfileId, c.BookingId })
                .IsUnique().HasFilter("[BookingId] IS NOT NULL");
            entity.HasOne<ApplicationUser>().WithMany().HasForeignKey(c => c.PatientUserId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(c => c.Nurse).WithMany().HasForeignKey(c => c.NurseProfileId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<Booking>().WithMany().HasForeignKey(c => c.BookingId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        model.Entity<CareMessage>(entity =>
        {
            entity.Property(m => m.Text).HasMaxLength(4000);
            entity.HasIndex(m => new { m.ConversationId, m.CreatedAtUtc });
            entity.HasOne<CareConversation>().WithMany(c => c.Messages).HasForeignKey(m => m.ConversationId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<ApplicationUser>().WithMany().HasForeignKey(m => m.SenderUserId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        model.Entity<CareMessageAttachment>(entity =>
        {
            entity.Property(a => a.FileName).HasMaxLength(180);
            entity.Property(a => a.ContentType).HasMaxLength(80);
            entity.HasIndex(a => new { a.UploaderUserId, a.MessageId, a.CreatedAtUtc });
            entity.HasOne<CareConversation>().WithMany().HasForeignKey(a => a.ConversationId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<CareMessage>().WithMany(m => m.Attachments)
                .HasForeignKey(a => new { a.MessageId, a.ConversationId })
                .HasPrincipalKey(m => new { m.Id, m.ConversationId }).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<ApplicationUser>().WithMany().HasForeignKey(a => a.UploaderUserId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        model.Entity<PatientNotificationPreference>(entity =>
        {
            entity.HasKey(p => p.PatientUserId);
            entity.HasOne<ApplicationUser>().WithOne().HasForeignKey<PatientNotificationPreference>(p => p.PatientUserId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        model.Entity<PatientPushDevice>(entity =>
        {
            entity.Property(d => d.Token).HasMaxLength(512);
            entity.Property(d => d.TokenHash).HasMaxLength(64);
            entity.Property(d => d.Platform).HasMaxLength(12);
            entity.HasIndex(d => d.TokenHash).IsUnique();
            entity.HasOne<ApplicationUser>().WithMany().HasForeignKey(d => d.PatientUserId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        model.Entity<UserNotification>(entity =>
        {
            entity.HasIndex(n => new { n.RecipientUserId, n.ReferenceId, n.ReminderSlotId })
                .IsUnique().HasFilter("[ReminderSlotId] IS NOT NULL");
        });

        model.Entity<CarePost>(entity =>
        {
            entity.Property(p => p.Title).HasMaxLength(160);
            entity.Property(p => p.Body).HasMaxLength(4000);
            entity.Property(p => p.AuthorDisplayName).HasMaxLength(160);
            entity.HasIndex(p => p.PublishedAtUtc);
        });
    }
}
