using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Payments.Application.Idempotency;

namespace Payments.Infrastructure.Persistence;

internal sealed class IdempotencyRecordConfiguration : IEntityTypeConfiguration<IdempotencyRecord>
{
    public void Configure(EntityTypeBuilder<IdempotencyRecord> builder)
    {
        builder.ToTable("idempotency_keys");
        // A PK por lojista é o que garante 1 pagamento por chave, com ou sem Redis (IDM-06, LCK-05).
        builder.HasKey(r => new { r.MerchantId, r.Key });
        builder.Property(r => r.MerchantId).HasMaxLength(100);
        builder.Property(r => r.Key).HasMaxLength(64);
        builder.Property(r => r.RequestHash).HasMaxLength(64).IsFixedLength();
        builder.Property(r => r.ResponseBody).HasColumnType("jsonb");
        builder.Property(r => r.Location).HasMaxLength(200);
    }
}
