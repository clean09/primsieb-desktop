using System.Windows.Media;

namespace PrimSieb.Ui;

/// <summary>
/// Hängt einen Handler nur bei Bedarf an die Bildschirmaktualisierung. Solange irgendein Handler angehängt ist,
/// zeichnet WPF 60-mal pro Sekunde neu – deshalb nichts dauerhaft anhängen, was im Leerlauf nichts zu tun hat.
/// </summary>
public sealed class FrameHook
{
    readonly EventHandler _h;
    bool _on;
    public FrameHook(Action a) => _h = (_, _) => a();
    public bool On
    {
        get => _on;
        set
        {
            if (value == _on) return;
            _on = value;
            if (value) CompositionTarget.Rendering += _h; else CompositionTarget.Rendering -= _h;
        }
    }
}
