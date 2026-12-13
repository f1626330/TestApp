using System.Text.Json.Serialization;

namespace CheckScanningSwath.Models
{
    public class RecipeRoot
    {
        [JsonPropertyName("info")]
        public RecipeInfo? Info { get; set; }
    }

    public class RecipeInfo
    {
        [JsonPropertyName("WaferLayout")]
        public WaferLayout? WaferLayout { get; set; }

        [JsonPropertyName("ScanInfo")]
        public ScanInfo? ScanInfo { get; set; }

        [JsonPropertyName("SwathInfo")]
        public List<SwathInfo>? SwathInfo { get; set; }
    }

    public class WaferLayout
    {
        [JsonPropertyName("DiePitch")]
        public DiePitch? DiePitch { get; set; }

        [JsonPropertyName("EdgeExclusion")]
        public double EdgeExclusion { get; set; }
    }

    public class DiePitch
    {
        [JsonPropertyName("Width")]
        public double Width { get; set; }

        [JsonPropertyName("Height")]
        public double Height { get; set; }
    }

    public class ScanInfo
    {
        [JsonPropertyName("SwathWidth")]
        public double SwathWidth { get; set; }

        [JsonPropertyName("DefaultOverlap")]
        public int DefaultOverlap { get; set; }

        [JsonPropertyName("ScanPixelSize")]
        public double? ScanPixelSize { get; set; }
    }

    public class SwathInfo
    {
        [JsonPropertyName("SwathDirection")]
        public string SwathDirection { get; set; } = "Swath_Normal";

        [JsonPropertyName("ScanArea")]
        public ScanArea? ScanArea { get; set; }
    }

    public class ScanArea
    {
        [JsonPropertyName("TopLeftWaferCoord")]
        public WaferCoord? TopLeftWaferCoord { get; set; }

        [JsonPropertyName("BottomRightWaferCoord")]
        public WaferCoord? BottomRightWaferCoord { get; set; }
    }

    public class WaferCoord
    {
        [JsonPropertyName("X")]
        public double X { get; set; }

        [JsonPropertyName("Y")]
        public double Y { get; set; }
    }

    public class ParsedRecipe
    {
        public int WaferSize { get; set; } = 300;
        public double WaferRadius { get; set; } = 150000;
        public DiePitch DiePitch { get; set; } = new();
        public double EdgeExclusion { get; set; }
        public double SwathWidth { get; set; }
        public double ScanPixelSize { get; set; }
        public int OverlapPx { get; set; }
        public double OverlapUm { get; set; }
        public List<SwathData> Swaths { get; set; } = new();
        public string RawJson { get; set; } = "";
    }

    public class SwathData
    {
        public string Direction { get; set; } = "";
        public double TlX { get; set; }
        public double TlY { get; set; }
        public double BrX { get; set; }
        public double BrY { get; set; }
    }

    public class SwathHistoryRecord
    {
        public long Id { get; set; }
        public string Name { get; set; } = "";
        public string Recipe { get; set; } = "";
        public int WaferSize { get; set; } = 200;
        public string CreatedAt { get; set; } = "";
    }
}
