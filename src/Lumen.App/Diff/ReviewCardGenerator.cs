using Avalonia;
using Avalonia.Controls;
using Avalonia.LogicalTree;
using AvaloniaEdit.Document;
using AvaloniaEdit.Rendering;

namespace Lumen.App.Diff;

/// <summary>Replaces each card placeholder character with the review card control for that line.</summary>
internal sealed class ReviewCardGenerator(DiffEditor owner) : VisualLineElementGenerator
{
    private readonly Dictionary<string, Control> _cards = new(StringComparer.Ordinal);
    private double _width = 600;

    public Control? Existing(string id) => _cards.GetValueOrDefault(id);

    public void Reset() => _cards.Clear();

    public void UpdateWidths(double viewWidth)
    {
        // Cards fill the code's width; on a narrow split side they shrink with it rather than overflow.
        double width = Math.Max(160, viewWidth - 28);
        if (Math.Abs(width - _width) < 0.5)
        {
            return;
        }

        _width = width;
        foreach (Control card in _cards.Values)
        {
            card.Width = width;
        }

        owner.TextView.Redraw();
    }

    public override int GetFirstInterestedOffset(int startOffset)
    {
        if (CurrentContext is null)
        {
            return -1;
        }

        TextDocument document = CurrentContext.Document;
        int end = CurrentContext.VisualLine.LastDocumentLine.EndOffset;
        for (int offset = startOffset; offset < end; offset++)
        {
            if (document.GetCharAt(offset) == DiffDocument.CardPlaceholder)
            {
                return offset;
            }
        }

        return -1;
    }

    public override VisualLineElement? ConstructElement(int offset)
    {
        DocumentLine line = CurrentContext.Document.GetLineByOffset(offset);
        if (owner.RowAt(line.LineNumber)?.CardId is not { } id)
        {
            return null;
        }

        if (!owner.ShowCards)
        {
            return new InlineObjectElement(1, LeavingWithTheView(new Border { Width = 0, Height = 0 }));
        }

        if (!_cards.TryGetValue(id, out Control? card))
        {
            card = owner.CardFactory?.Invoke(id);
            if (card is null)
            {
                return null;
            }

            card.Width = _width;

            // A member lens is a line of its own, not a card: no gap around it.
            card.Margin = card.Classes.Contains("inline-line") ? default : new Thickness(0, 6, 0, 10);
            card.SizeChanged += (_, e) =>
            {
                if (Math.Abs(e.PreviousSize.Height - e.NewSize.Height) > 0.5)
                {
                    owner.TextView.Redraw();
                }
            };
            _cards[id] = LeavingWithTheView(card);
        }

        return new InlineObjectElement(1, card);
    }

    /// <summary>
    /// The text view makes itself the card's parent and never takes that back, so a card scrolled away, replaced or
    /// closed with its view would go on listening to the window for its styles, and the window would keep the card and
    /// the whole review behind it. The card therefore has its parent only while it is in the window.
    /// </summary>
    private Control LeavingWithTheView(Control card)
    {
        card.AttachedToVisualTree += (_, _) =>
        {
            if (card.Parent is null)
            {
                ((ISetLogicalParent)card).SetParent(owner.TextView);
            }
        };
        card.DetachedFromVisualTree += (_, _) => ((ISetLogicalParent)card).SetParent(null);
        return card;
    }
}
