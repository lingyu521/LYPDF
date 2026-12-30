// SPDX-License-Identifier: GPL-3.0-only
using System.Collections.Generic;

namespace PdfViewer.WinUI;

// Only settled text and width changes. No document, preview bitmap or editor references.
internal sealed class ContentDraftHistory
{
    internal readonly record struct Frame(string Text, int Start, int Length, PdfTextWidthMode Mode, double Width, bool Backwards = false)
    {
        internal (int Anchor, int Caret) Selection()
        {
            int start = PdfTextSelectionMap.SnapIndex(Text, Start);
            int end = Length <= 0 ? start : PdfTextSelectionMap.SnapIndex(Text, Start + Length, trailingBias: true);
            return Backwards ? (end, start) : (start, end);
        }
    }
    private readonly List<Frame> _frames = [];
    private int _index = -1;
    private int _characters;

    internal void Record(Frame frame)
    {
        if (_index >= 0)
        {
            var prior = _frames[_index];
            if (prior.Text == frame.Text && prior.Mode == frame.Mode && prior.Width.Equals(frame.Width))
            {
                _frames[_index] = frame;
                return;
            }
        }
        while (_frames.Count > _index + 1) Remove(_frames.Count - 1);
        _frames.Add(frame);
        _characters += frame.Text.Length;
        while (_frames.Count > 1 && (_characters > 524288 || _frames.Count > 128)) Remove(0);
        _index = _frames.Count - 1;
    }

    private void Remove(int index)
    {
        _characters -= _frames[index].Text.Length;
        _frames.RemoveAt(index);
    }

    internal Frame? Step(bool redo)
    {
        int next = _index + (redo ? 1 : -1);
        if ((uint)next >= (uint)_frames.Count) return null;
        _index = next;
        return _frames[next];
    }
}
