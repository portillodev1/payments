using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Payments.Application.Create;

namespace Payments.Application.Idempotency;

/// <summary>
/// Hash do payload sobre os campos desserializados numa ordem fixa, não sobre os bytes: espaçamento ou ordem de
/// campos diferente no corpo dá o mesmo hash (IDM-07).
/// </summary>
public static class RequestHash
{
    public static string Compute(CreatePaymentRequest request)
    {
        var canonical = JsonSerializer.Serialize(
            new { request.MerchantId, request.AmountInCents, request.Currency, request.CardToken });
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)));
    }
}
