using ControlHome.Application.Identity;
using ControlHome.Domain.Devices;
using ControlHome.Domain.Homes;
using ControlHome.Domain.Notifications;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace ControlHome.Infrastructure.Persistence.Configurations;

internal sealed class PersonConfiguration : IEntityTypeConfiguration<Person>
{
    public void Configure(EntityTypeBuilder<Person> builder)
    {
        builder.ToTable("Person");
        builder.HasKey(p => p.Id);
        builder.Property(p => p.Id).ValueGeneratedNever();
        builder.Property(p => p.Name).HasMaxLength(Person.NameMaxLength).IsRequired();
        builder.Property(p => p.State).HasConversion<string>().HasMaxLength(16).IsUnicode(false);
        builder.Property(p => p.DeviceState).HasConversion<string>().HasMaxLength(16).IsUnicode(false);
        builder.Property(p => p.StateSinceUtc).HasConversion(UtcDateTime.Converter).HasColumnType("datetime2(3)");
        builder.Property(p => p.CreatedAtUtc).HasConversion(UtcDateTime.Converter).HasColumnType("datetime2(3)");

        // With the account goes the person: a private person must not turn into one that the Admins manage.
        builder.HasOne<AppUser>().WithMany().HasForeignKey(p => p.UserId).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(p => p.UserId).IsUnique();
        builder.HasMany(p => p.Trackers).WithOne().HasForeignKey(t => t.PersonId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class PersonTrackerConfiguration : IEntityTypeConfiguration<PersonTracker>
{
    public void Configure(EntityTypeBuilder<PersonTracker> builder)
    {
        builder.ToTable("PersonTracker");

        // An endpoint belongs to one person.
        builder.HasKey(t => t.EndpointId);
        builder.Property(t => t.EndpointId).ValueGeneratedNever();
        builder.HasOne<Endpoint>().WithMany().HasForeignKey(t => t.EndpointId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class NotificationConfiguration : IEntityTypeConfiguration<Notification>
{
    public void Configure(EntityTypeBuilder<Notification> builder)
    {
        builder.ToTable("Notification");
        builder.HasKey(n => n.Id);
        builder.Property(n => n.Id).ValueGeneratedNever();
        builder.Property(n => n.Title).HasMaxLength(Notification.TitleMaxLength).IsRequired();
        builder.Property(n => n.Message).HasMaxLength(Notification.MessageMaxLength);
        builder.Property(n => n.Code).HasMaxLength(Notification.CodeMaxLength);
        builder.Property(n => n.CreatedAtUtc).HasConversion(UtcDateTime.Converter).HasColumnType("datetime2(3)");
        builder.Property(n => n.LastAtUtc).HasConversion(UtcDateTime.Converter).HasColumnType("datetime2(3)");
        builder.Property(n => n.ReadAtUtc).HasConversion(UtcDateTime.Converter).HasColumnType("datetime2(3)");
        builder.HasOne<AppUser>().WithMany().HasForeignKey(n => n.UserId).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(n => new { n.UserId, n.LastAtUtc }).IsDescending(false, true);
        builder.HasIndex(n => n.LastAtUtc);
    }
}
