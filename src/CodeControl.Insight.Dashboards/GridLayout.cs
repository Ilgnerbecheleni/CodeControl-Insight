namespace CodeControl.Insight.Dashboards;

/// <summary>Regras da grade: limites, colisões e encaixe. Não conhece pixels nem a interface.</summary>
public static class GridLayout
{
    public const int Columns = 24;

    /// <summary>Limita posição e tamanho às bordas da grade e ao mínimo do componente.</summary>
    public static Widget Clamp(Widget widget)
    {
        var definition = WidgetCatalog.Get(widget.Type);
        var width = Math.Clamp(widget.Width, definition.MinWidth, Columns);
        var height = Math.Clamp(widget.Height, definition.MinHeight, 40);
        return widget with
        {
            Width = width,
            Height = height,
            X = Math.Clamp(widget.X, 0, Columns - width),
            Y = Math.Max(0, widget.Y)
        };
    }

    /// <summary>Aplica a nova posição de um componente e empurra para baixo os que ficarem sob ele.</summary>
    public static IReadOnlyList<Widget> Place(IReadOnlyList<Widget> widgets, Widget moved)
    {
        moved = Clamp(moved);
        var placed = new List<Widget> { moved };
        foreach (var widget in widgets.Where(w => w.Id != moved.Id).OrderBy(w => w.Y).ThenBy(w => w.X))
        {
            var candidate = widget;
            while (placed.FirstOrDefault(candidate.Overlaps) is { } blocking) candidate = candidate with { Y = blocking.Bottom };
            placed.Add(candidate);
        }
        // Mantém a ordem original para não reordenar a navegação por teclado.
        var byId = placed.ToDictionary(w => w.Id);
        return [.. widgets.Select(w => byId[w.Id]), .. widgets.Any(w => w.Id == moved.Id) ? [] : new[] { moved }];
    }

    /// <summary>Encontra o primeiro espaço livre, varrendo de cima para baixo.</summary>
    public static (int X, int Y) FindSpace(IReadOnlyList<Widget> widgets, int width, int height)
    {
        for (var y = 0; ; y++)
        {
            for (var x = 0; x <= Columns - width; x++)
            {
                var probe = new Widget(Guid.Empty, WidgetType.Text, x, y, width, height, new WidgetOptions());
                if (!widgets.Any(probe.Overlaps)) return (x, y);
            }
        }
    }

    public static int Rows(IReadOnlyList<Widget> widgets) => widgets.Count == 0 ? 0 : widgets.Max(w => w.Bottom);
}

/// <summary>Histórico de desfazer e refazer baseado em estados imutáveis.</summary>
public sealed class UndoHistory<T>(T initial, int capacity = 100)
{
    private readonly LinkedList<T> _undo = [];
    private readonly Stack<T> _redo = [];

    public T Current { get; private set; } = initial;
    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;

    public void Push(T state)
    {
        _undo.AddLast(Current);
        if (_undo.Count > capacity) _undo.RemoveFirst();
        _redo.Clear();
        Current = state;
    }

    public T Undo()
    {
        if (_undo.Last is not { } previous) return Current;
        _undo.RemoveLast();
        _redo.Push(Current);
        return Current = previous.Value;
    }

    public T Redo()
    {
        if (!_redo.TryPop(out var next)) return Current;
        _undo.AddLast(Current);
        return Current = next;
    }
}
