namespace Payments.Domain.Tests;

public class PaymentTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset T1 = T0.AddSeconds(3);
    private static readonly DateTimeOffset T2 = T0.AddSeconds(9);

    private static Payment NewPayment() => Payment.Create("loja-123", 15990, "BRL", T0);

    // DOM-01
    [Fact]
    public void Pagamento_valido_nasce_Pending_com_id_v7_e_datas_iguais_ao_instante_informado()
    {
        var payment = Payment.Create("loja-123", 15990, "BRL", T0);

        Assert.Equal(PaymentStatus.Pending, payment.Status);
        Assert.Equal(7, payment.Id.Version);
        Assert.Equal(T0, payment.CreatedAt);
        Assert.Equal(T0, payment.UpdatedAt);
        Assert.Equal("loja-123", payment.MerchantId);
        Assert.Equal(15990, payment.AmountInCents);
        Assert.Equal("BRL", payment.Currency);
    }

    // DOM-02
    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Valor_nao_positivo_e_rejeitado(long amountInCents)
    {
        Assert.Throws<DomainException>(() => Payment.Create("loja-123", amountInCents, "BRL", T0));
    }

    // DOM-03
    [Theory]
    [InlineData("USD")]
    [InlineData("brl")]
    public void Moeda_diferente_de_BRL_e_rejeitada(string currency)
    {
        Assert.Throws<DomainException>(() => Payment.Create("loja-123", 15990, currency, T0));
    }

    // DOM-04
    [Fact]
    public void Pagamento_pendente_autorizado_fica_Authorized_com_transacao_e_data_atualizada()
    {
        var payment = NewPayment();

        payment.Authorize("acq_1", T1);

        Assert.Equal(PaymentStatus.Authorized, payment.Status);
        Assert.Equal("acq_1", payment.AcquirerTransactionId);
        Assert.Equal(T1, payment.UpdatedAt);
    }

    // DOM-05
    [Fact]
    public void Pagamento_pendente_recusado_fica_Declined_com_motivo_e_data_atualizada()
    {
        var payment = NewPayment();

        payment.Decline("insufficient_funds", T1);

        Assert.Equal(PaymentStatus.Declined, payment.Status);
        Assert.Equal("insufficient_funds", payment.DeclineReason);
        Assert.Equal(T1, payment.UpdatedAt);
    }

    // DOM-06
    [Fact]
    public void Autorizacao_repetida_com_a_mesma_transacao_nao_muda_nada()
    {
        var payment = NewPayment();
        payment.Authorize("acq_1", T1);

        payment.Authorize("acq_1", T2);

        Assert.Equal(PaymentStatus.Authorized, payment.Status);
        Assert.Equal("acq_1", payment.AcquirerTransactionId);
        Assert.Equal(T1, payment.UpdatedAt);
    }

    // DOM-07
    [Fact]
    public void Recusa_repetida_com_o_mesmo_motivo_nao_muda_nada()
    {
        var payment = NewPayment();
        payment.Decline("insufficient_funds", T1);

        payment.Decline("insufficient_funds", T2);

        Assert.Equal(PaymentStatus.Declined, payment.Status);
        Assert.Equal("insufficient_funds", payment.DeclineReason);
        Assert.Equal(T1, payment.UpdatedAt);
    }

    // DOM-08
    [Fact]
    public void Pagamento_recusado_nao_pode_ser_autorizado()
    {
        var payment = NewPayment();
        payment.Decline("insufficient_funds", T1);

        Assert.Throws<InvalidPaymentTransitionException>(() => payment.Authorize("acq_1", T2));
        Assert.Equal(PaymentStatus.Declined, payment.Status);
    }

    // DOM-08
    [Fact]
    public void Pagamento_autorizado_nao_pode_ser_autorizado_com_outra_transacao()
    {
        var payment = NewPayment();
        payment.Authorize("acq_1", T1);

        Assert.Throws<InvalidPaymentTransitionException>(() => payment.Authorize("acq_2", T2));
        Assert.Equal("acq_1", payment.AcquirerTransactionId);
    }

    // DOM-09
    [Fact]
    public void Pagamento_autorizado_nao_pode_ser_recusado()
    {
        var payment = NewPayment();
        payment.Authorize("acq_1", T1);

        Assert.Throws<InvalidPaymentTransitionException>(() => payment.Decline("insufficient_funds", T2));
        Assert.Equal(PaymentStatus.Authorized, payment.Status);
    }

    // DOM-09
    [Fact]
    public void Pagamento_recusado_nao_pode_ser_recusado_com_outro_motivo()
    {
        var payment = NewPayment();
        payment.Decline("insufficient_funds", T1);

        Assert.Throws<InvalidPaymentTransitionException>(() => payment.Decline("invalid_card", T2));
        Assert.Equal("insufficient_funds", payment.DeclineReason);
    }

    // STK-02
    [Fact]
    public void Reconsulta_de_pagamento_pendente_marca_a_data_e_mantem_Pending()
    {
        var payment = NewPayment();

        payment.RequestStatusCheck(T1);

        Assert.Equal(T1, payment.LastStatusCheckAt);
        Assert.Equal(PaymentStatus.Pending, payment.Status);
    }

    // STK-05
    [Fact]
    public void Pagamento_autorizado_nao_pode_ter_reconsulta_pedida()
    {
        var payment = NewPayment();
        payment.Authorize("acq_1", T1);

        Assert.Throws<InvalidPaymentTransitionException>(() => payment.RequestStatusCheck(T2));
        Assert.Null(payment.LastStatusCheckAt);
    }

    // STK-05
    [Fact]
    public void Pagamento_recusado_nao_pode_ter_reconsulta_pedida()
    {
        var payment = NewPayment();
        payment.Decline("insufficient_funds", T1);

        Assert.Throws<InvalidPaymentTransitionException>(() => payment.RequestStatusCheck(T2));
        Assert.Null(payment.LastStatusCheckAt);
    }
}
