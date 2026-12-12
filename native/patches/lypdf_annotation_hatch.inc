// Copyright 2026 The LYpdfium Authors. BSD-style license; see PDFium LICENSE.

namespace {

struct SharedHatchInfo {
  FS_RECTF shape;
  uint32_t color;
  float tile_width;
  float tile_height;
  float scale;
  int multiply;
};

constexpr unsigned long kMaxSharedHatchBytes = 128 * 1024;

bool IsSharedTileSize(float value) {
  return std::isfinite(value) && value >= 0.05f && value <= 4096.0f;
}

bool IsSharedPatternScale(float value) {
  return std::isfinite(value) && value >= 0.025f && value <= 64.0f;
}

bool IsSharedHatchShape(const ByteString& subtype) {
  return subtype == "Square" || subtype == "Circle" || subtype == "Polygon";
}

}  // namespace

// The portable normal appearance is written separately. This extra tile is
// what editors use when regenerating a named hatch after a geometry change.
extern "C" FPDF_EXPORT FPDF_BOOL FPDF_CALLCONV
FPDFAnnot_SetLypdfHatchInfo(FPDF_ANNOTATION handle,
                          FPDF_BYTESTRING name,
                          FPDF_BYTESTRING cell,
                          float width,
                          float height,
                          float scale,
                          uint32_t color,
                          float opacity,
                          FPDF_BOOL multiply) {
  auto* annotation = CPDFAnnotContextFromFPDFAnnotation(handle);
  if (!pdfium::IsAuthed() || !annotation || !name || !*name || !cell ||
      !*cell || !IsSharedTileSize(width) || !IsSharedTileSize(height) ||
      !IsSharedPatternScale(scale) || !std::isfinite(opacity) ||
      opacity < 0.0f || opacity > 1.0f)
    return false;
  auto dictionary = annotation->GetMutableAnnotDict();
  if (!IsSharedHatchShape(dictionary->GetNameFor("Subtype")))
    return false;

  auto* document = annotation->GetPage()->GetDocument();
  auto tile = document->New<CPDF_Dictionary>();
  tile->SetNewFor<CPDF_Name>("Type", "Pattern");
  tile->SetNewFor<CPDF_Number>("PatternType", 1);
  tile->SetNewFor<CPDF_Number>("PaintType", 1);
  tile->SetNewFor<CPDF_Number>("TilingType", 1);
  tile->SetRectFor("BBox", CFX_FloatRect(0, 0, width, height));
  tile->SetNewFor<CPDF_Number>("XStep", width);
  tile->SetNewFor<CPDF_Number>("YStep", height);
  tile->SetNewFor<CPDF_Dictionary>("Resources");
  auto matrix = tile->SetNewFor<CPDF_Array>("Matrix");
  for (float value : {scale, 0.0f, 0.0f, scale, 0.0f, 0.0f})
    matrix->AppendNew<CPDF_Number>(value);
  auto stream = document->NewIndirect<CPDF_Stream>(std::move(tile));
  stream->SetData(ByteString(cell).unsigned_span());

  dictionary->SetNewFor<CPDF_Reference>("Pattern", document, stream->GetObjNum());
  dictionary->SetNewFor<CPDF_String>("PatternName", ByteString(name));
  auto rgb = dictionary->SetNewFor<CPDF_Array>("PatternColor");
  for (int shift : {16, 8, 0})
    rgb->AppendNew<CPDF_Number>(static_cast<float>((color >> shift) & 255) / 255);
  if (scale != 1.0f)
    dictionary->SetNewFor<CPDF_Number>("PatternScale", scale);
  else
    dictionary->RemoveFor("PatternScale");
  if (opacity != 1.0f) {
    dictionary->SetNewFor<CPDF_Number>("FillOpacity", opacity);
    dictionary->SetNewFor<CPDF_Number>("ca", opacity);
  }
  if (multiply)
    dictionary->SetNewFor<CPDF_Name>("BM", "Multiply");
  return true;
}

extern "C" FPDF_EXPORT FPDF_BOOL FPDF_CALLCONV
FPDFAnnot_GetLypdfHatchInfo(FPDF_ANNOTATION handle, SharedHatchInfo* info) {
  auto* annotation = CPDFAnnotContextFromFPDFAnnotation(handle);
  if (!annotation || !info)
    return false;
  const auto* dictionary = annotation->GetAnnotDict();
  const auto subtype = dictionary->GetNameFor("Subtype");
  const auto intent = dictionary->GetNameFor("IT");
  if (!IsSharedHatchShape(subtype) ||
      dictionary->GetIntegerFor("Rotation") != 0 ||
      dictionary->GetIntegerFor("Rotate") != 0 ||
      (!intent.IsEmpty() && !(subtype == "Polygon" && intent == "Polygon")) ||
      dictionary->KeyExist("ITEx") ||
      dictionary->KeyExist("IRT") || dictionary->KeyExist("Measure") ||
      dictionary->KeyExist("OC") || dictionary->KeyExist("PV_CloudOwner"))
    return false;
  const auto appearance = dictionary->GetDictFor("AP");
  const auto pattern = dictionary->GetStreamFor("Pattern");
  if (!appearance || !appearance->GetStreamFor("N") || !pattern ||
      pattern->GetRawSize() == 0 || pattern->GetRawSize() > kMaxSharedHatchBytes)
    return false;
  const auto tile = pattern->GetDict();
  const auto resources = tile->GetDictFor("Resources");
  if (tile->GetIntegerFor("PatternType") != 1 ||
      tile->GetIntegerFor("PaintType") != 1 ||
      tile->GetIntegerFor("TilingType") != 1 || !resources ||
      !resources->GetKeys().empty())
    return false;
  const float width = GetMarkupNumber(*tile, "XStep");
  const float height = GetMarkupNumber(*tile, "YStep");
  const auto matrix = tile->GetArrayFor("Matrix");
  const auto tile_bounds = tile->GetRectFor("BBox");
  if (!IsSharedTileSize(width) || !IsSharedTileSize(height) ||
      !matrix || matrix->size() != 6 ||
      std::abs(tile_bounds.left) > 0.001f ||
      std::abs(tile_bounds.bottom) > 0.001f ||
      std::abs(tile_bounds.right - width) > 0.001f ||
      std::abs(tile_bounds.top - height) > 0.001f)
    return false;
  const float scale = matrix->GetFloatAt(0);
  if (!IsSharedPatternScale(scale) || matrix->GetFloatAt(3) != scale ||
      matrix->GetFloatAt(1) != 0 || matrix->GetFloatAt(2) != 0 ||
      matrix->GetFloatAt(4) != 0 || matrix->GetFloatAt(5) != 0)
    return false;
  auto rect = dictionary->GetRectFor("Rect");
  if (subtype == "Polygon") {
    const auto vertices = dictionary->GetArrayFor("Vertices");
    if (!vertices || vertices->size() < 6 || vertices->size() > 8192 ||
        (vertices->size() % 2) != 0)
      return false;
  } else {
    const auto insets = dictionary->GetArrayFor("RD");
    if (!insets || insets->size() != 4)
      return false;
    const std::array<float, 4> margin = {insets->GetFloatAt(0),
        insets->GetFloatAt(1), insets->GetFloatAt(2), insets->GetFloatAt(3)};
    for (float value : margin) {
      if (!std::isfinite(value) || value < 0.0f)
        return false;
    }
    rect.left += margin[0];
    rect.top -= margin[1];
    rect.right -= margin[2];
    rect.bottom += margin[3];
  }
  const uint32_t color = GetMarkupColor(*dictionary, "PatternColor");
  const auto mode = dictionary->GetNameFor("BM");
  if (color == 0 || (!mode.IsEmpty() && mode != "Normal" && mode != "Multiply") ||
      !std::isfinite(rect.left) || !std::isfinite(rect.top) ||
      !std::isfinite(rect.right) || !std::isfinite(rect.bottom) ||
      rect.right <= rect.left || rect.top <= rect.bottom)
    return false;
  *info = {{rect.left, rect.top, rect.right, rect.bottom}, color, width,
           height, scale, mode == "Multiply"};
  return true;
}

// Only copy bounded raw data here. Managed code accepts the supported compression
// and verifies the complete vector cell before offering document editing.
extern "C" FPDF_EXPORT unsigned long FPDF_CALLCONV
FPDFAnnot_GetLypdfHatchData(FPDF_ANNOTATION handle,
                          uint8_t* buffer,
                          unsigned long capacity,
                          int* flate) {
  auto* annotation = CPDFAnnotContextFromFPDFAnnotation(handle);
  if (!annotation || !flate)
    return 0;
  const auto pattern = annotation->GetAnnotDict()->GetStreamFor("Pattern");
  if (!pattern || pattern->GetRawSize() == 0 ||
      pattern->GetRawSize() > kMaxSharedHatchBytes)
    return 0;
  const auto tile = pattern->GetDict();
  const auto filter = tile->GetNameFor("Filter");
  if (tile->KeyExist("DecodeParms") ||
      (tile->KeyExist("Filter") && filter != "FlateDecode"))
    return 0;
  *flate = filter == "FlateDecode";
  const auto size = pattern->GetRawSize();
  if (!buffer || capacity < size)
    return static_cast<unsigned long>(size);
  auto access = pdfium::MakeRetain<CPDF_StreamAcc>(pattern);
  access->LoadAllDataRaw();
  const auto bytes = access->GetSpan();
  if (bytes.size() != size)
    return 0;
  std::copy(bytes.begin(), bytes.end(), buffer);
  return static_cast<unsigned long>(size);
}

// Keep the original edit tile while replacing an ordinary shared hatch in
// the same document. Geometry changes still get a fresh normal appearance.
extern "C" FPDF_EXPORT FPDF_BOOL FPDF_CALLCONV
FPDFAnnot_CopyLypdfHatchTile(FPDF_ANNOTATION from,
                           FPDF_ANNOTATION to,
                           FPDF_BOOL keep_appearance) {
  auto* source = CPDFAnnotContextFromFPDFAnnotation(from);
  auto* target = CPDFAnnotContextFromFPDFAnnotation(to);
  if (!pdfium::IsAuthed() || !source || !target || source == target ||
      source->GetPage()->GetDocument() != target->GetPage()->GetDocument())
    return false;
  const auto* original = source->GetAnnotDict();
  auto replacement = target->GetMutableAnnotDict();
  const auto name = original->GetUnicodeTextFor("PatternName");
  if (name.IsEmpty() || name != replacement->GetUnicodeTextFor("PatternName") ||
      original->GetUnicodeTextFor("NM") != replacement->GetUnicodeTextFor("NM") ||
      !original->GetStreamFor("Pattern"))
    return false;
  for (const auto* key : {"Pattern", "PatternName", "PatternColor", "PatternScale"}) {
    if (const auto value = original->GetObjectFor(key))
      replacement->SetFor(key, value->Clone());
    else
      replacement->RemoveFor(key);
  }
  if (keep_appearance) {
    for (const auto* key : {"AP", "AS", "Rect", "RD"}) {
      if (const auto value = original->GetObjectFor(key))
        replacement->SetFor(key, value->Clone());
      else
        replacement->RemoveFor(key);
    }
  }
  return true;
}
