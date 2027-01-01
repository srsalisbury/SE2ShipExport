namespace SE2ShipExport;

public enum StepState { Waiting, Running, Done, Warning, Failed }

/// <summary>Where an export stands; a notice is just a message.</summary>
public enum CardStatus { Queued, Running, Done, Failed, Notice }

/// <summary>One step as the window draws it.</summary>
/// <param name="Fraction">How far it is, 0 to 1.</param>
/// <param name="Detail">A count while it runs, its result afterwards.</param>
public sealed record StepView(string Name, StepState State, double Fraction, string Detail);

/// <summary>A card as the window draws it: an immutable copy of an <see cref="ExportProgress"/>, for the UI thread.</summary>
/// <param name="Ship">Its name; empty on a notice.</param>
/// <param name="Overall">How far the whole export is, 0 to 1.</param>
/// <param name="FlashUntil">Highlighted until then (UTC).</param>
public sealed record CardView(CardStatus Status, string Title, string Ship, double Overall, StepView[] Steps,
    string Footer, TimeSpan Elapsed, DateTime FlashUntil);
