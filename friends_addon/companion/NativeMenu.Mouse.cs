// SPDX-License-Identifier: GPL-3.0-or-later
#nullable enable
using System.Drawing;

namespace OpenSmash.Launcher;

sealed partial class DropLink
{
    int _travel;
    public bool Front => _process != 0 && GameKeys.Smash() is var window && window != 0 && GameKeys.Process(window) == _process;
    public void Target(int target)
    {
        if (_view is not { } v || v.ReadInt32(48) == target) return;
        _travel = 0;
        Take(56);
        Take(60);
        v.Write(48, target);
    }

    unsafe int Take(int offset)
    {
        if (_view is not { } v) return 0;
        byte* p = null;
        v.SafeMemoryMappedViewHandle.AcquirePointer(ref p);
        try { return Interlocked.Exchange(ref *(int*)(p + offset), 0); }
        finally { v.SafeMemoryMappedViewHandle.ReleasePointer(); }
    }

    public int Position => _view?.ReadInt32(52) ?? 0;
    public int Click() => Take(56);
    public int Wheel() => MenuInput.Steps(ref _travel, Take(60));
}

sealed partial class NativeMenu
{
    internal void MouseTile(int index, bool click)
    {
        if (Typing || !Open || index < 0 || index >= _tiles.Count || _tiles[index].Look == TileLook.Said) return;
        Choose(index);
        if (click) Press(DropKey.Yes);
    }

    internal void MouseTab(int tab)
    {
        if (!Typing && Tab >= 0 && tab >= 0 && tab < Tabs.Length && tab != Tab) Turned(tab - Tab);
    }
}

sealed partial class DropPanel
{
    readonly List<(RectangleF Box, int Index)> _hits = new();
    RectangleF _body;
    int _drawTurn, _lastPoint, _wheelTurn = -1;
    PointF _pointer;
    bool Scrolled => _wheelTurn == _menu.Turn;

    public bool Pad(DropKey key)
    {
        // The first pad press brings an off-screen choice back before it can act.
        bool hidden = Scrolled && !_hits.Any(h => h.Index == _menu.Chosen);
        _wheelTurn = -1;
        if (hidden && key is DropKey.Yes or DropKey.More) return true;
        return _menu.Press(key);
    }

    void MouseLayout(float x, float top, float height)
    {
        _hits.Clear();
        _drawTurn = _menu.Turn;
        _body = new(x - Wide / 2, top - height, Wide, height);
    }
    void MouseRow(int i, float x, float y, float w, float h) =>
        _hits.Add((new(x - w / 2, y - h / 2, w, h), i));

    public void Mouse(DropLink link, bool open, bool arena, bool may)
    {
        if (!may || _menu.Typing || !link.Front) { link.Target(0); _pointer = MenuInput.At(0); return; }
        int closedTarget = arena ? (_menu.Tv is { Place: not TvPlace.Off } && _menu.StageScreen == "select" ? -3 : _menu.Tv is { Place: not TvPlace.Off } && _menu.StageScreen == "bgm" ? -4 : 2) : link.Top ? 1 : 0;
        link.Target(open ? -1 : closedTarget);
        int point = link.Position;
        _pointer = MenuInput.At(point);
        bool moved = point != _lastPoint;
        _lastPoint = point;
        if (!open)
        {
            if (arena && _menu.Tv is { Place: not TvPlace.Off } tv && _menu.StageScreen is "select" or "bgm")
            {
                int clickStage = link.Click();
                if (clickStage != 0)
                {
                    PointF ps = MenuInput.At(clickStage);
                    if (_menu.StageScreen == "select" && Math.Abs(ps.X - (-715)) < 155 && Math.Abs(ps.Y - (-335)) < 27)
                    { tv.InMatches(!tv.Matches); link.Sound(2); }
                    else if (_menu.StageScreen == "bgm" && Math.Abs(ps.X - (-720)) < 120 && Math.Abs(ps.Y - 225) < 32)
                    { tv.InMatches(true); tv.StageSelect(true); link.Sound(2); }
                }
            }
            return;
        }
        if (!_open) return;
        int click = link.Click(), steps = link.Wheel();
        if (_drawTurn != _menu.Turn) return; // a different page or a changed list
        PointF p = click != 0 ? MenuInput.At(click) : _pointer;
        if (!_body.Contains(p))
        {
            if (click != 0) link.Close();
            return;
        }
        if (steps != 0 && click == 0)
        {
            var tiles = _menu.Tiles;
            if (tiles.Count == 0) return;
            _first = MenuInput.Scroll(_first, steps, tiles.Count, i => tiles[i].Row);
            _wheelTurn = _menu.Turn;
            return;
        }
        if (click != 0 && p.Y > _body.Bottom - HeadHigh)
        {
            float x = p.X - _body.Left;
            if (_menu.Tab >= 0 && x >= 14 && x < Wide - 14) _menu.MouseTab((int)((x - 14) * 3 / (Wide - 28)));
            else if (_menu.Tab < 0 && x < 64 && !_menu.Press(DropKey.Back)) link.Close();
            return;
        }
        if (moved || click != 0)
            foreach (var hit in _hits)
                if (hit.Box.Contains(p)) { _menu.MouseTile(hit.Index, click != 0); return; }
    }

    HudSprite Sign(int image, float x, float y, float w, float h)
    {
        bool over = !_menu.Open && Math.Abs(_pointer.X - x) < w / 2 && Math.Abs(_pointer.Y - y) < h / 2;
        return HudSprite.Still(image, x, y, w, h, over ? 0xffaaffff : 0xffffffff);
    }
}
