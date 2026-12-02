using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Processing.Domain;

namespace Processing.Infrastructure.Persistence;

internal sealed class PaymentAttemptConfiguration : IEntityTypeConfiguration<PaymentAttempt>
{
    public void Configure(EntityTypeBuilder<PaymentAttempt> builder)
    {
        // Só tentativas concluídas são gravadas (FIX-01, lição L-001): o banco aceita só os estados finais.
        builder.ToTable("payment_attempts", t => t.HasCheckConstraint(
            "ck_payment_attempts_status", "status IN ('Approved', 'Declined')"));
        builder.HasKey(a => a.Id);
        builder.Property(a => a.Id).ValueGeneratedNever();
        builder.HasIndex(a => a.PaymentId);
        builder.Property(a => a.Status).HasConversion<string>().HasMaxLength(20);
        builder.Property(a => a.AcquirerTransactionId).HasMaxLength(100);
        builder.Property(a => a.DeclineReason).HasMaxLength(200);
        builder.Property(a => a.CompletedAt).IsRequired();
    }
}
