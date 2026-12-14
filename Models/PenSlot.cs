using System;
using System.Collections.Generic;

namespace ChinphaJournal.Models
{
    public enum PenKind { InkPen = 0, Pencil = 1, Highlighter = 2 }
    public enum EraserKind { ByStroke = 0, ByPoint = 1, HighlighterOnly = 2 }
    public enum ShapeSnapMode { Off = 0, CommonOnly = 1, PolygonsOnly = 2, AllShapes = 3 }
    public enum PaperTemplate { RuledMedium = 0, RuledNarrow = 1, Grid = 2, Dotted = 3, Cornell = 4, Blank = 5 }
    public enum PaperSizePreset { A4Portrait = 0, A4Landscape = 1, Slide16x9 = 2, LongScroll = 3 }
    public enum PaperTint { White = 0, Cream = 1, DarkBoard = 2 }

    public class PenSlot
    {
        public PenKind Kind { get; set; } = PenKind.InkPen;
        public string ColorHex { get; set; } = "#18181B";
        public double Size { get; set; } = 2.8;
    }

    public class SavedStamp
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public string Name { get; set; } = "Mẫu mới";
        public string StrokesBase64 { get; set; } = "";
    }

    public class JournalConfig
    {
        public List<PenSlot> Pens { get; set; } = new()
        {
            new PenSlot { Kind = PenKind.InkPen, ColorHex = "#18181B", Size = 2.6 },
            new PenSlot { Kind = PenKind.InkPen, ColorHex = "#1D4ED8", Size = 2.6 },
            new PenSlot { Kind = PenKind.InkPen, ColorHex = "#DC2626", Size = 2.6 },
            new PenSlot { Kind = PenKind.Pencil, ColorHex = "#3F3F46", Size = 2.4 },
            new PenSlot { Kind = PenKind.Highlighter, ColorHex = "#FACC15", Size = 16.0 }
        };
        public List<SavedStamp> Stamps { get; set; } = new();
        public int ActivePenIndex { get; set; } = 0;
        public EraserKind EraserMode { get; set; } = EraserKind.ByStroke;
        public ShapeSnapMode ShapeMode { get; set; } = ShapeSnapMode.Off;
        public bool EnableScratchOut { get; set; } = true;
        public bool AllowMouseDraw { get; set; } = true;
        public bool DarkMode { get; set; } = false;
        public string Language { get; set; } = "vi";
        public bool DockAtBottom { get; set; } = false;
        public bool ShowSidebar { get; set; } = true;
    }

    public class PageElementData
    {
        public string Kind { get; set; } = "IMAGE"; // IMAGE, RTF, TXT, TAPE
        public string Payload { get; set; } = "";
        public double Left { get; set; }
        public double Top { get; set; }
        public double Width { get; set; }
        public double Height { get; set; }
        public double Rotation { get; set; } = 0;
    }

    public class PageData
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public string PageTitle { get; set; } = "";
        public DateTime CreatedAt { get; set; } = DateTime.Now;
        public PaperTemplate Template { get; set; } = PaperTemplate.RuledMedium;
        public PaperSizePreset SizePreset { get; set; } = PaperSizePreset.A4Portrait;
        public PaperTint Tint { get; set; } = PaperTint.White;
        public string? BackgroundImageBase64 { get; set; } = null;
        public string StrokesBase64 { get; set; } = "";
        public List<PageElementData> Elements { get; set; } = new();

        public (double w, double h) GetDimensions() => SizePreset switch
        {
            PaperSizePreset.A4Landscape => (1260, 890),
            PaperSizePreset.Slide16x9 => (1280, 720),
            PaperSizePreset.LongScroll => (980, 2200),
            _ => (900, 1272)
        };
    }

    public class NotebookData
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public string Title { get; set; } = "Sổ tay mới";
        public string CoverColor { get; set; } = "#2563EB";
        public string? CoverImageBase64 { get; set; } = null;
        public bool IsPinned { get; set; } = false;
        public DateTime CreatedAt { get; set; } = DateTime.Now;
        public DateTime UpdatedAt { get; set; } = DateTime.Now;
        public List<PageData> Pages { get; set; } = new() { new PageData() };
    }
}