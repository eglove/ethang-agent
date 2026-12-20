namespace Acme.Billing;

/// <summary>One line of an invoice: what was sold and for how much.</summary>
public sealed record InvoiceLine(string Description, decimal Amount);
