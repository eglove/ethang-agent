using System;
using System.Collections.Generic;

namespace Acme.Billing;

/// <summary>One invoice: its lines, its currency and the total they add up to.</summary>
public sealed class Invoice
{
  private readonly List<InvoiceLine> _lines = [];

  public Invoice(string currency) => Currency = currency;

  public string Currency { get; }

  public IReadOnlyList<InvoiceLine> Lines => _lines;

  public void Add(InvoiceLine line) => _lines.Add(line);

  /// <summary>The invoice total, rounded half-up at the line level.</summary>
  public decimal Total
  {
    get
    {
      decimal total = 0m;
      foreach (InvoiceLine line in _lines)
      {
        total += Math.Round(line.Amount, 2, MidpointRounding.AwayFromZero);
      }

      return total;
    }
  }
}
