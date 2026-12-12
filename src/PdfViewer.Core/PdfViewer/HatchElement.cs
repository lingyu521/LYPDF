using System.Text.Json.Serialization;

namespace PdfViewer;

[JsonPolymorphic(TypeDiscriminatorPropertyName = "t")]
[JsonDerivedType(typeof(HatchLine), "line")]
[JsonDerivedType(typeof(HatchCircle), "circle")]
[JsonDerivedType(typeof(HatchEllipse), "ellipse")]
[JsonDerivedType(typeof(HatchPolygon), "polygon")]
[JsonDerivedType(typeof(HatchBezier), "bezier")]
public abstract class HatchElement
{
}
