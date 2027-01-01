using System;
using System.Collections.Generic;
using StudyCompanion.Models;

namespace StudyCompanion.Helpers.Pdf
{
    public sealed class PdfJumpHistory
    {
        private readonly Stack<PdfScrollPosition> _jumpBackStack = new();
        private readonly Stack<PdfScrollPosition> _jumpForwardStack = new();

        public bool CanGoBack => _jumpBackStack.Count > 0;
        public bool CanGoForward => _jumpForwardStack.Count > 0;

        public PdfScrollPosition? PeekBack() =>
            _jumpBackStack.Count > 0 ? _jumpBackStack.Peek() : null;

        public void RecordJump(PdfScrollPosition current, uint targetPageIndex, float targetNormalizedY)
        {
            if (current.PageIndex != targetPageIndex || Math.Abs(current.NormalizedY - targetNormalizedY) > 0.08f)
            {
                _jumpBackStack.Push(current);
                _jumpForwardStack.Clear();
            }
        }

        public bool TryPopBack(PdfScrollPosition current, out PdfScrollPosition target)
        {
            if (_jumpBackStack.Count == 0)
            {
                target = default;
                return false;
            }

            _jumpForwardStack.Push(current);
            target = _jumpBackStack.Pop();
            return true;
        }

        public bool TryPopForward(PdfScrollPosition current, out PdfScrollPosition target)
        {
            if (_jumpForwardStack.Count == 0)
            {
                target = default;
                return false;
            }

            _jumpBackStack.Push(current);
            target = _jumpForwardStack.Pop();
            return true;
        }

        public void Clear()
        {
            _jumpBackStack.Clear();
            _jumpForwardStack.Clear();
        }
    }
}

