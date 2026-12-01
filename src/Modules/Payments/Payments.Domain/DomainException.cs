namespace Payments.Domain;

/// <summary>Regra de negócio violada.</summary>
public class DomainException(string message) : Exception(message);
