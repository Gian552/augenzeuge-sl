using DisplayKit.Elements;
using LabApi.Features.Wrappers;
using UnityEngine;
using UnityEngine.UIElements;
using UiPosition = UnityEngine.UIElements.Position;

namespace Augenzeuge
{
    internal sealed class Marker
    {
        private const int Cols = 8, Rows = 3, Cells = Cols * Rows;
        private const float Cell = 22, Gap = 4, Pad = 4, Frame = 3, Left = 12, Top = 40;
        private const float W = Cols * Cell + (Cols - 1) * Gap + 2 * (Pad + Frame);
        private const float H = Rows * Cell + (Rows - 1) * Gap + 2 * (Pad + Frame);

        private static readonly Color[] Colors =
        {
            new Color(1, 0, 0), new Color(1, 1, 0), new Color(0, 1, 0), new Color(0, 1, 1), new Color(0, 0, 1), new Color(1, 0, 1),
        };

        private readonly byte[] _key;
        private readonly long _start;
        private readonly int _slotMs;
        private readonly DisplayCanvas _canvas;
        private readonly DisplayElement[] _cells = new DisplayElement[Cells];
        private readonly int[] _shown = new int[Cells];
        private long _slot = -1;

        public Marker(Player player, byte[] key, long start, int slotMs, long now, float scale)
        {
            _key = key;
            _start = start;
            _slotMs = slotMs;

            _canvas = DisplayCanvas.Create();
            _canvas.SortOrder = 30000; // above all other UI
            _canvas.Position.Position = UiPosition.Absolute;
            _canvas.Position.Top = Top; // fixed distance, the ping display does not scale
            _canvas.Position.Left = Left;
            _canvas.Size.Width = W * scale;
            _canvas.Size.Height = H * scale;

            DisplayElement box = Box(_canvas, 0, 0, W, H, scale);
            box.Background.Color = Color.white;
            Box(box, Frame, Frame, W - 2 * Frame, H - 2 * Frame, scale).Background.Color = Color.black;
            for (int i = 0; i < Cells; i++)
            {
                _shown[i] = -1;
                _cells[i] = Box(box, Frame + Pad + i % Cols * (Cell + Gap), Frame + Pad + i / Cols * (Cell + Gap), Cell, Cell, scale);
            }
            Update(now);
            _canvas.Spawn(player.ReferenceHub);
        }

        public void Update(long now)
        {
            long slot = System.Math.Max(0, (now - _start) / _slotMs);
            if (slot == _slot)
                return;
            _slot = slot;
            int[] code = Code(_key, slot);
            for (int i = 0; i < Cells; i++)
            {
                if (_shown[i] == code[i])
                    continue;
                _shown[i] = code[i];
                _cells[i].Background.Color = Colors[code[i]];
            }
        }

        public void Destroy() => _canvas.Destroy();

        internal static int[] Code(byte[] key, long slot)
        {
            var code = new int[Cells];
            for (int n = 0, block = 0; n < Cells; block++)
                foreach (byte b in Channel.Hmac(key, Channel.Utf8("m1|" + slot + "|" + block)))
                    if (b < 252 && n < Cells)
                        code[n++] = b % 6;
            return code;
        }

        private static DisplayElement Box(DisplayElement parent, float x, float y, float w, float h, float scale)
        {
            var e = new DisplayElement(parent);
            e.Position.Position = UiPosition.Absolute;
            e.Position.Left = x * scale;
            e.Position.Top = y * scale;
            e.Size.Width = w * scale;
            e.Size.Height = h * scale;
            return e;
        }
    }
}
