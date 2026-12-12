// Copyright 2026 The LYpdfium Authors. BSD-style license; see PDFium LICENSE.

#include <algorithm>
#include <array>
#include <charconv>
#include <cmath>
#include <optional>
#include <string>
#include <vector>

#include "core/fdrm/fx_crypt_sha.h"
#include "core/fpdfapi/parser/cpdf_simple_parser.h"
#include "core/fpdfapi/parser/cpdf_stream_acc.h"
#include "core/fpdfapi/parser/fpdf_parser_decode.h"
#include "core/fpdfdoc/cpdf_color_utils.h"
#include "third_party/zlib/zlib.h"

namespace {

class MarkupAppearanceDigest {
 public:
  MarkupAppearanceDigest() {
    CryptSha256Start(&context_);
    CryptSha256Start(&stream_context_);
  }

  bool Add(const CPDF_Object* object, int depth = 0) {
    if (depth > 30 || ++objects_ > 4096)
      return false;
    if (!object)
      return AddText("missing");

    auto direct = object->GetDirect();
    if (!direct)
      return false;
    if (!AddText(ByteString::FormatInteger(direct->GetType()).AsStringView()))
      return false;

    if (const auto* stream = direct->AsStream()) {
      if (stream->GetRawSize() > remaining_)
        return false;
      auto bytes = pdfium::MakeRetain<CPDF_StreamAcc>(
          pdfium::WrapRetain(stream));
      bytes->LoadAllDataRaw();
      auto dict = stream->GetDict();
      auto filters = GetDecoderArray(dict);
      if (!filters || !AddDictionary(*dict, depth, true))
        return false;
      if (filters->empty())
        return AddText("") && Add(nullptr, depth + 1) &&
               AddStreamData(bytes->GetSpan());
      // A saved empty stream can still contain a Flate header. StreamAcc's
      // filtered accessor returns the raw bytes when the decoded data is empty.
      auto decoded = PDF_DataDecode(bytes->GetSpan(), 0, false, *filters);
      return decoded && AddText(decoded->image_encoding.AsStringView()) &&
             Add(decoded->image_params.Get(), depth + 1) &&
             AddStreamData(pdfium::span(decoded->data));
    }
    if (const auto* dict = direct->AsDictionary())
      return AddDictionary(*dict, depth, false);
    if (const auto* array = direct->AsArray()) {
      if (!AddText("["))
        return false;
      for (size_t i = 0; i < array->size(); ++i) {
        if (!Add(array->GetObjectAt(i).Get(), depth + 1))
          return false;
      }
      return AddText("]");
    }
    if (direct->IsNumber()) {
      // Revu serializes unchanged PDF numbers to seven significant digits.
      // Use PDFium's float value and normalize the spelling across saves.
      float value = direct->GetNumber();
      if (!std::isfinite(value))
        return false;
      std::array<char, 32> number{};
      auto [end, error] = std::to_chars(number.data(), number.data() + number.size(),
                                        value == 0 ? 0.0f : value,
                                        std::chars_format::general, 7);
      return error == std::errc() && AddText(ByteStringView(number.data(), end - number.data()));
    }
    return AddText(direct->GetString().AsStringView());
  }

  bool AddText(ByteStringView value) { return AddBytes(value.unsigned_span()); }

  void Finish(pdfium::span<uint8_t, 32> appearance,
              pdfium::span<uint8_t, 32> streams) {
    CryptSha256Finish(&context_, appearance);
    CryptSha256Finish(&stream_context_, streams);
  }

 private:
  bool AddBytes(pdfium::span<const uint8_t> data) {
    if (data.size() > remaining_)
      return false;
    remaining_ -= data.size();
    AddToHash(context_, data);
    return true;
  }

  bool AddStreamData(pdfium::span<const uint8_t> data) {
    if (!AddBytes(data))
      return false;
    AddToHash(stream_context_, data);
    return true;
  }

  static void AddToHash(CryptSha2Context& context,
                        pdfium::span<const uint8_t> data) {
    uint32_t length = static_cast<uint32_t>(data.size());
    std::array<uint8_t, 4> prefix{
        static_cast<uint8_t>(length >> 24), static_cast<uint8_t>(length >> 16),
        static_cast<uint8_t>(length >> 8), static_cast<uint8_t>(length)};
    CryptSha256Update(&context, prefix);
    CryptSha256Update(&context, data);
  }
  bool AddDictionary(const CPDF_Dictionary& dict, int depth, bool stream) {
    auto keys = dict.GetKeys();
    std::sort(keys.begin(), keys.end());
    if (!AddText("<<"))
      return false;
    for (const auto& key : keys) {
      if (stream && (key == "Length" || key == "Filter" || key == "DecodeParms"))
        continue;
      if (!AddText(key.AsStringView()) ||
          !Add(dict.GetObjectFor(key.AsStringView()).Get(), depth + 1))
        return false;
    }
    return AddText(">>");
  }

  CryptSha2Context context_;
  CryptSha2Context stream_context_;
  size_t remaining_ = 8 * 1024 * 1024;
  size_t objects_ = 0;
};

struct MarkupStyle {
  uint32_t stroke = 0;
  uint32_t fill = 0;
  float width = -1.0f;
  float stroke_opacity = -1.0f;
  float fill_opacity = -1.0f;
  // Unknown, solid, dashed, cloudy, other.
  int line_style = 0;
};

float GetMarkupNumber(const CPDF_Dictionary& dict, ByteStringView key) {
  auto object = dict.GetDirectObjectFor(key);
  if (!object || !object->IsNumber())
    return -1.0f;
  float value = object->GetNumber();
  return std::isfinite(value) && value >= 0 ? value : -1.0f;
}

uint32_t GetMarkupColor(const CPDF_Dictionary& dict, ByteStringView key) {
  auto array = dict.GetArrayFor(key);
  if (!array || (array->size() != 1 && array->size() != 3 && array->size() != 4))
    return 0;
  auto color = fpdfdoc::CFXColorFromArray(*array);
  auto component = [](float x) {
    return std::isfinite(x)
               ? static_cast<uint32_t>(std::round(std::clamp(x, 0.0f, 1.0f) * 255))
               : 0u;
  };
  uint32_t red, green, blue;
  switch (color.nColorType) {
    case CFX_Color::Type::kGray:
      red = green = blue = component(color.fColor1);
      break;
    case CFX_Color::Type::kRGB:
      red = component(color.fColor1);
      green = component(color.fColor2);
      blue = component(color.fColor3);
      break;
    case CFX_Color::Type::kCMYK:
      red = component((1 - color.fColor1) * (1 - color.fColor4));
      green = component((1 - color.fColor2) * (1 - color.fColor4));
      blue = component((1 - color.fColor3) * (1 - color.fColor4));
      break;
    default:
      return 0;
  }
  return 0xff000000u | (red << 16) | (green << 8) | blue;
}

}  // namespace

extern "C" FPDF_EXPORT FPDF_BOOL FPDF_CALLCONV
FPDFAnnot_GetLypdfAppearanceDigest(FPDF_ANNOTATION handle,
                                   uint8_t* digest,
                                   size_t size) {
  auto* annotation = CPDFAnnotContextFromFPDFAnnotation(handle);
  if (!annotation || !digest || size != 64)
    return false;
  const auto* dictionary = annotation->GetAnnotDict();
  if (!dictionary->GetDictFor("AP"))
    return false;

  MarkupAppearanceDigest hash;
  constexpr const char* keys[] = {
      "Subtype", "Rect", "RD", "AP", "AS", "C", "IC", "BS", "Border", "BE",
      "CA", "ca", "FillOpacity", "BM", "LE", "L", "CL", "LL",
      "LLE", "QuadPoints", "Vertices", "InkList", "Rotate"};
  for (const char* key : keys) {
    if (!hash.Add(dictionary->GetObjectFor(key).Get()))
      return false;
  }
  if (dictionary->GetNameFor("Subtype") == "FreeText") {
    for (const char* key : {"Contents", "DA", "DS", "RC", "Q"}) {
      if (!hash.Add(dictionary->GetObjectFor(key).Get()))
        return false;
    }
  }
  if (dictionary->KeyExist("PatternName")) {
    for (const char* key : {"PatternName", "PatternColor", "PatternScale"}) {
      if (!hash.Add(dictionary->GetObjectFor(key).Get()))
        return false;
    }
  }
  if (dictionary->GetNameFor("IT") == "CircleArc") {
    for (const char* key : {"Angle1", "Angle2", "Rotation"}) {
      if (!hash.Add(dictionary->GetObjectFor(key).Get()))
        return false;
    }
  }
  if (dictionary->KeyExist("Curves") &&
      !hash.Add(dictionary->GetObjectFor("Curves").Get()))
    return false;
  // SAFETY: caller provides a writable 64-byte buffer.
  auto output = UNSAFE_BUFFERS(pdfium::span(digest, size)).first<64u>();
  hash.Finish(output.first<32u>(), output.last<32u>());
  return true;
}

extern "C" FPDF_EXPORT FPDF_BOOL FPDF_CALLCONV
FPDFAnnot_GetLypdfMarkupStyle(FPDF_ANNOTATION handle, MarkupStyle* style) {
  auto* annotation = CPDFAnnotContextFromFPDFAnnotation(handle);
  if (!annotation || !style)
    return false;
  const auto* dictionary = annotation->GetAnnotDict();
  *style = {};
  style->stroke = GetMarkupColor(*dictionary, "C");
  style->fill = GetMarkupColor(*dictionary, "IC");
  style->stroke_opacity = GetMarkupNumber(*dictionary, "CA");
  // Revu edits its fill-opacity field when regenerating the appearance.
  style->fill_opacity = GetMarkupNumber(*dictionary, "FillOpacity");
  if (style->fill_opacity < 0)
    style->fill_opacity = GetMarkupNumber(*dictionary, "ca");
  if (auto border = dictionary->GetDictFor("BS")) {
    style->width = GetMarkupNumber(*border, "W");
    auto name = border->GetNameFor("S");
    style->line_style = name.IsEmpty() || name == "S" ? 1 : name == "D" ? 2 : 4;
  } else if (auto border_array = dictionary->GetArrayFor("Border");
             border_array && border_array->size() >= 3) {
    style->width = border_array->GetFloatAt(2);
    style->line_style = border_array->GetArrayAt(3) ? 2 : 1;
  }
  if (auto effect = dictionary->GetDictFor("BE");
      effect && effect->GetNameFor("S") == "C") {
    style->line_style = 3;
  }
  return true;
}

// /AP stays authoritative. These keys let another editor show the correct
// property values and use the same values when it deliberately rebuilds /AP.
extern "C" FPDF_EXPORT FPDF_BOOL FPDF_CALLCONV
FPDFAnnot_SetLypdfMarkupBorder(FPDF_ANNOTATION handle,
                              float width,
                              const float* dash_values,
                              size_t dash_count,
                              float fill_opacity) {
  auto* annotation = CPDFAnnotContextFromFPDFAnnotation(handle);
  if (!pdfium::IsAuthed() || !annotation || !std::isfinite(width) || width < 0 ||
      dash_count > 8 || (!dash_values && dash_count != 0) ||
      !std::isfinite(fill_opacity) || fill_opacity > 1)
    return false;
  // SAFETY: caller provides dash_count floats when dash_count is nonzero.
  auto dash = UNSAFE_BUFFERS(pdfium::span(dash_values, dash_count));
  for (float length : dash) {
    if (!std::isfinite(length) || length < 0)
      return false;
  }
  auto dictionary = annotation->GetMutableAnnotDict();
  auto border = dictionary->GetOrCreateDictFor("BS");
  border->SetNewFor<CPDF_Name>("S", dash.empty() ? "S" : "D");
  border->SetNewFor<CPDF_Number>("W", width);
  if (!dash.empty()) {
    auto values = border->SetNewFor<CPDF_Array>("D");
    for (float length : dash)
      values->AppendNew<CPDF_Number>(length);
  }
  if (fill_opacity >= 0) {
    dictionary->SetNewFor<CPDF_Number>("ca", fill_opacity);
    dictionary->SetNewFor<CPDF_Number>("FillOpacity", fill_opacity);
  }
  return true;
}

extern "C" FPDF_EXPORT FPDF_BOOL FPDF_CALLCONV
FPDFAnnot_SetLypdfShapeInset(FPDF_ANNOTATION handle,
                            float left,
                            float top,
                            float right,
                            float bottom) {
  auto* annotation = CPDFAnnotContextFromFPDFAnnotation(handle);
  const std::array<float, 4> insets = {left, top, right, bottom};
  if (!pdfium::IsAuthed() || !annotation ||
      !std::all_of(insets.begin(), insets.end(),
                   [](float value) { return std::isfinite(value) && value >= 0; }))
    return false;
  auto dictionary = annotation->GetMutableAnnotDict();
  auto kind = dictionary->GetNameFor("Subtype");
  if (kind != "Square" && kind != "Circle")
    return false;
  auto array = dictionary->SetNewFor<CPDF_Array>("RD");
  for (float value : insets)
    array->AppendNew<CPDF_Number>(value);
  return true;
}

extern "C" FPDF_EXPORT FPDF_BOOL FPDF_CALLCONV
FPDFAnnot_SetLypdfLineEnds(FPDF_ANNOTATION handle,
                         const FS_POINTF* start,
                         const FS_POINTF* end,
                         FPDF_BYTESTRING start_style,
                         FPDF_BYTESTRING end_style,
                         float start_scale,
                         float end_scale) {
  auto* annotation = CPDFAnnotContextFromFPDFAnnotation(handle);
  if (!pdfium::IsAuthed() || !annotation || !start || !end ||
      !start_style || !end_style)
    return false;
  auto dictionary = annotation->GetMutableAnnotDict();
  auto subtype = dictionary->GetNameFor("Subtype");
  if (subtype != "Line" && subtype != "PolyLine")
    return false;
  if (subtype == "Line") {
    const std::array<float, 4> coordinates = {start->x, start->y, end->x, end->y};
    if (!std::all_of(coordinates.begin(), coordinates.end(),
                     [](float value) { return std::isfinite(value); }))
      return false;
    auto line = dictionary->SetNewFor<CPDF_Array>("L");
    for (float coordinate : coordinates)
      line->AppendNew<CPDF_Number>(coordinate);
  }
  auto endings = dictionary->SetNewFor<CPDF_Array>("LE");
  endings->AppendNew<CPDF_Name>(start_style);
  endings->AppendNew<CPDF_Name>(end_style);
  // Revu can use this optional scale when replacing the standard appearance.
  if (std::isfinite(start_scale) && std::isfinite(end_scale) &&
      (start_scale > 0 || end_scale > 0)) {
    auto scales = dictionary->SetNewFor<CPDF_Array>("LES");
    scales->AppendNew<CPDF_Number>(start_scale);
    scales->AppendNew<CPDF_Number>(end_scale);
  }
  return true;
}

namespace {

constexpr size_t kMaxRevuPolylineVertices = 256;

bool ReadRevuPathCoordinates(const CPDF_Array& array, double dx, double dy,
                             pdfium::span<double> updated) {
  if (array.size() != updated.size())
    return false;
  for (size_t index = 0; index < updated.size(); ++index) {
    auto value = array.GetDirectObjectAt(index);
    if (!value || !value->IsNumber())
      return false;
    updated[index] = value->GetNumber() + (index % 2 == 0 ? dx : dy);
    if (!std::isfinite(static_cast<float>(updated[index])))
      return false;
  }
  return true;
}

}  // namespace

extern "C" FPDF_EXPORT FPDF_BOOL FPDF_CALLCONV
FPDFAnnot_TranslateLypdfStyledLine(FPDF_ANNOTATION handle, float dx, float dy) {
  auto* annotation = CPDFAnnotContextFromFPDFAnnotation(handle);
  if (!pdfium::IsAuthed() || !annotation || !std::isfinite(dx) ||
      !std::isfinite(dy)) {
    return false;
  }

  auto dictionary = annotation->GetMutableAnnotDict();
  // Invisible, hidden, no-zoom, no-rotate, no-view, read-only and locks.
  constexpr int kUnsupportedFlags = 1 | 2 | 8 | 16 | 32 | 64 | 128 | 256;
  auto style = dictionary->GetArrayFor("LineStyle");
  auto appearances = dictionary->GetDictFor("AP");
  auto normal = appearances ? appearances->GetStreamFor("N") : nullptr;
  const auto subtype = dictionary->GetNameFor("Subtype");
  const bool polyline = subtype == "PolyLine";
  if ((!polyline && subtype != "Line") ||
      (polyline && dictionary->KeyExist("Curves")) ||
      (dictionary->GetIntegerFor("F") & kUnsupportedFlags) != 0 ||
      dictionary->KeyExist("IRT") || dictionary->KeyExist("Popup") ||
      dictionary->KeyExist("OC") || dictionary->KeyExist("Measure") ||
      !style || style->size() < 2 ||
      dictionary->GetByteStringFor("LineStyleName").IsEmpty() || !normal ||
      !normal->GetDict()->GetArrayFor("BBox")) {
    return false;
  }

  const char* geometry_key = polyline ? "Vertices" : "L";
  const auto source = dictionary->GetArrayFor(geometry_key);
  const auto box = dictionary->GetArrayFor("Rect");
  if (!source || !box || source->size() % 2 || source->size() < 4 ||
      source->size() > kMaxRevuPolylineVertices * 2 ||
      (!polyline && source->size() != 4)) {
    return false;
  }
  std::vector<double> vertices(source->size());
  std::array<double, 4> bounds;
  if (!ReadRevuPathCoordinates(*source, dx, dy, vertices) ||
      !ReadRevuPathCoordinates(*box, dx, dy, bounds) ||
      bounds[0] >= bounds[2] || bounds[1] >= bounds[3] ||
      (!polyline && vertices[0] == vertices[2] && vertices[1] == vertices[3])) {
    return false;
  }
  // A zero offset probes eligibility without changing an annotation dictionary.
  if (dx == 0 && dy == 0)
    return true;

  // MatchRect places the original Form at the new rectangle. Updating the
  // PDF arrays directly also avoids changing the bounds of a shared Form.
  auto line = dictionary->SetNewFor<CPDF_Array>(geometry_key);
  auto rect = dictionary->SetNewFor<CPDF_Array>("Rect");
  for (double coordinate : vertices)
    line->AppendNew<CPDF_Number>(static_cast<float>(coordinate));
  for (double coordinate : bounds)
    rect->AppendNew<CPDF_Number>(static_cast<float>(coordinate));
  return true;
}

namespace {

enum class RevuLineProfile {
  kDouble, kRoad, kTracks, kFenceCircle, kFenceSquare, kZigZag, kInsulation,
  kGas, kHotWater
};

constexpr double kRailPositionTolerance = 0.002;
constexpr double kRailMaxCoordinate = 20000;
constexpr double kRailMaxLength = 4096;
constexpr float kRevuMinimumStrokeWidth = 0.01f;
constexpr double kRevuMaximumStrokeWidth = 20;
constexpr char kRevuCapturedPatternScale[] = "PV_StyledLineScale";

bool IsRevuPatternScale(double value) {
  return std::isfinite(value) && value >= kRevuMinimumStrokeWidth &&
         value <= kRevuMaximumStrokeWidth;
}

template <size_t N>
bool ReadRailNumbers(const CPDF_Array* source, std::array<double, N>& values) {
  if (!source || source->size() != N)
    return false;
  for (size_t index = 0; index < N; ++index) {
    auto value = source->GetDirectObjectAt(index);
    if (!value || !value->IsNumber())
      return false;
    values[index] = value->GetNumber();
    if (!std::isfinite(values[index]) || std::abs(values[index]) > kRailMaxCoordinate)
      return false;
  }
  return true;
}

bool RailNumberAt(const CPDF_Array& array, size_t index, float expected) {
  auto value = array.GetDirectObjectAt(index);
  return value && value->IsNumber() && value->GetNumber() == expected;
}

bool RailBooleanAt(const CPDF_Array& array, size_t index, bool expected) {
  auto value = array.GetDirectObjectAt(index);
  return value && value->IsBoolean() && (value->GetInteger() != 0) == expected;
}

bool HasRevuPatternScaleFlag(const CPDF_Array& style) {
  auto flag = style.GetDirectObjectAt(0);
  return flag && flag->IsBoolean();
}

std::optional<RevuLineProfile> ReadRevuRailProfile(const CPDF_Dictionary& annotation) {
  auto style = annotation.GetArrayFor("LineStyle");
  auto name = annotation.GetByteStringFor("LineStyleName");
  if (!style || (style->size() != 3 && style->size() != 4) ||
      !HasRevuPatternScaleFlag(*style))
    return std::nullopt;
  std::array<double, 1> left, right;
  if (!ReadRailNumbers(style->GetArrayAt(1).Get(), left) || left[0] != -3 ||
      !ReadRailNumbers(style->GetArrayAt(style->size() - 1).Get(), right) || right[0] != 3)
    return std::nullopt;
  if (name == "Double" && style->size() == 3)
    return RevuLineProfile::kDouble;
  if (style->size() != 4)
    return std::nullopt;

  auto middle = style->GetArrayAt(2);
  std::array<double, 3> dashes;
  if (name == "Road" && ReadRailNumbers(middle.Get(), dashes) &&
      dashes == std::array<double, 3>{0, 3, -3})
    return RevuLineProfile::kRoad;

  if (name != "Tracks" || !middle || middle->size() != 4 ||
      !RailNumberAt(*middle, 0, 0) || !RailNumberAt(*middle, 1, -4) ||
      !RailNumberAt(*middle, 3, -4))
    return std::nullopt;
  auto tick = middle->GetArrayAt(2);
  constexpr std::array<float, 10> kTickNumbers{0, 0, 1, 0, 0, 0, -4, 1, 0, 4};
  if (!tick || tick->size() != kTickNumbers.size() || !RailBooleanAt(*tick, 3, false))
    return std::nullopt;
  for (size_t index = 0; index < kTickNumbers.size(); ++index) {
    if (index != 3 && !RailNumberAt(*tick, index, kTickNumbers[index]))
      return std::nullopt;
  }
  return RevuLineProfile::kTracks;
}

struct RevuLineAppearance {
  ByteString operators;
  CFX_FloatRect path_bounds;
};

constexpr size_t kMaxRevuAppearanceBytes = 1024 * 1024;

class RevuLinePainter {
 public:
  RevuLinePainter(const std::array<double, 4>& ends, double length, double width, double layout_scale)
      : x_(ends[0]), y_(ends[1]), length_(length),
        ux_((ends[2] - ends[0]) / length), uy_((ends[3] - ends[1]) / length),
        width_(width), layout_scale_(layout_scale) {
    IncludePoint(0, 0);
  }

  double Length() const { return length_; }
  double Ux() const { return ux_; }
  double Uy() const { return uy_; }
  double Width() const { return width_; }
  double LayoutScale() const { return layout_scale_; }

  std::array<double, 2> Point(double along, double across) const {
    return {x_ + along * ux_ + across * uy_, y_ + along * uy_ - across * ux_};
  }

  void IncludePoint(double along, double across) {
    IncludeCoordinates(Point(along, across));
  }

  void IncludeCoordinates(const std::array<double, 2>& point) {
    const float x = static_cast<float>(point[0] * layout_scale_);
    const float y = static_cast<float>(point[1] * layout_scale_);
    auto& bounds = appearance_.path_bounds;
    if (!has_bounds_) {
      bounds = CFX_FloatRect(x, y, x, y);
      has_bounds_ = true;
    } else {
      bounds.left = std::min(bounds.left, x);
      bounds.bottom = std::min(bounds.bottom, y);
      bounds.right = std::max(bounds.right, x);
      bounds.top = std::max(bounds.top, y);
    }
  }

  void EmitNumber(double value) {
    if (!valid_)
      return;
    std::array<char, 32> buffer;
    auto [last, error] = std::to_chars(buffer.data(), buffer.data() + buffer.size(),
                                      value, std::chars_format::fixed, 6);
    if (error != std::errc()) {
      valid_ = false;
      return;
    }
    Emit(ByteStringView(buffer.data(), last - buffer.data()));
    Emit(" ");
  }

  void Emit(ByteStringView token) {
    if (!valid_)
      return;
    tokens_ += token.GetLength();
    if (tokens_ > kMaxRevuAppearanceBytes) {
      valid_ = false;
      return;
    }
    output_.append(token.unterminated_c_str(), token.GetLength());
  }

  void EmitPoint(double along, double across) {
    EmitCoordinates(Point(along, across));
  }

  void EmitCoordinates(const std::array<double, 2>& point) {
    IncludeCoordinates(point);
    const auto [x, y] = point;
    EmitNumber(x * layout_scale_);
    EmitNumber(y * layout_scale_);
  }

  std::optional<RevuLineAppearance> Finish() {
    if (!valid_)
      return std::nullopt;
    appearance_.operators = ByteString(ByteStringView(output_.data(), output_.size()));
    return std::move(appearance_);
  }

 private:
  double x_;
  double y_;
  double length_;
  double ux_;
  double uy_;
  double width_;
  double layout_scale_;
  bool valid_ = true;
  bool has_bounds_ = false;
  size_t tokens_ = 0;
  std::string output_;
  RevuLineAppearance appearance_;
};

template <size_t N>
bool MatchesRevuGraphicShape(const CPDF_Array* shape,
                             const std::array<float, N>& values) {
  if (!shape || shape->size() != N || !RailBooleanAt(*shape, 3, false))
    return false;
  for (size_t index = 0; index < N; ++index) {
    if (index != 3 && !RailNumberAt(*shape, index, values[index]))
      return false;
  }
  return true;
}

std::optional<RevuLineProfile> ReadRevuGraphicProfile(
    const CPDF_Array& style,
    ByteStringView name) {
  if (style.size() != 2 || !HasRevuPatternScaleFlag(style))
    return std::nullopt;
  const auto component = style.GetArrayAt(1);
  if (!component || !RailNumberAt(*component, 0, 0))
    return std::nullopt;

  if (name == "Zig Zag" && component->size() == 2) {
    constexpr std::array<float, 16> kZigZag{
        7, 7, 1, 0, 0, -7, 0, 1, -3, -4, 1, 4, 3, 1, 7, 0};
    if (MatchesRevuGraphicShape(component->GetArrayAt(1).Get(), kZigZag))
      return RevuLineProfile::kZigZag;
    return std::nullopt;
  }
  if (component->size() != 3 || !RailNumberAt(*component, 1, 22))
    return std::nullopt;

  const auto shape = component->GetArrayAt(2);
  if (name == "Fenceline Circle") {
    constexpr std::array<float, 43> kCircle{
        2, 2, 1, 0,
        0, 0, -2,
        2, 1.10457f, -2, 2, 2, -1.10457f, 2, 2, 0,
        2, 2, 1.10457f, 2, 1.10457f, 2, 2, 0, 2,
        2, -1.10457f, 2, 2, -2, 1.10457f, 2, -2, 0,
        2, -2, -1.10457f, 2, -1.10457f, -2, 2, 0, -2};
    if (MatchesRevuGraphicShape(shape.Get(), kCircle))
      return RevuLineProfile::kFenceCircle;
  }
  if (name == "Fenceline Square") {
    constexpr std::array<float, 19> kSquare{
        2, 2, 1, 0, 0, -2, -2, 1, 2, -2, 1, 2, 2, 1, -2, 2, 1, -2, -2};
    if (MatchesRevuGraphicShape(shape.Get(), kSquare))
      return RevuLineProfile::kFenceSquare;
  }
  return std::nullopt;
}

template <typename Project>
void EmitRevuGraphicShape(const CPDF_Array& shape,
                          double center,
                          RevuLinePainter& painter,
                          Project project) {
  // ReadRevuGraphicProfile checks every command and operand before painting.
  for (size_t index = 4; index < shape.size();) {
    const int command = shape.GetIntegerAt(index);
    const size_t count = command == 2 ? 3 : 1;
    for (size_t pair = 0; pair < count; ++pair, index += 3) {
      painter.EmitCoordinates(project(center + shape.GetFloatAt(index + 1),
                                      shape.GetFloatAt(index + 2)));
    }
    painter.Emit(command == 0 ? "m " : command == 1 ? "l " : "c ");
  }
}

bool PaintRevuGraphic(RevuLineProfile profile,
                      const CPDF_Array& style,
                      RevuLinePainter& painter) {
  const auto component = style.GetArrayAt(1);
  const bool is_fence = profile == RevuLineProfile::kFenceCircle ||
                        profile == RevuLineProfile::kFenceSquare;
  const auto shape = component->GetArrayAt(is_fence ? 2 : 1);
  const double gap = is_fence ? component->GetFloatAt(1) : 0;
  const double lead = shape->GetFloatAt(0);
  const double trailing = shape->GetFloatAt(1);
  const double pitch = gap + lead + trailing;
  const double length = painter.Length();

  double station = 0;
  for (; station + pitch <= length; station += pitch) {
    if (is_fence) {
      painter.EmitPoint(station, 0);
      painter.Emit("m ");
      painter.EmitPoint(station + gap, 0);
      painter.Emit("l S ");
    }
    EmitRevuGraphicShape(*shape, station + gap + lead, painter,
                         [&](double along, double across) {
                           return painter.Point(along, across);
                         });
    if (is_fence)
      painter.Emit("h ");
  }
  if (station < length) {
    painter.EmitPoint(station, 0);
    painter.Emit("m ");
    if (is_fence && station + gap <= length) {
      // The straight run fits, but a complete final symbol does not.
      painter.EmitPoint(station + gap, 0);
      painter.Emit("l S ");
    } else {
      painter.EmitPoint(length, 0);
      painter.Emit("l ");
    }
  }
  painter.Emit("S ");
  return true;
}

// Revu stores the repeat in the annotation as 53 tagged point pairs. Decode
// that bounded program and let the validated original appearance confirm
// its meaning before allowing an edit.
RetainPtr<const CPDF_Array> ReadRevuInsulationProgram(const CPDF_Array& style) {
  if (style.size() != 2 || !HasRevuPatternScaleFlag(style))
    return nullptr;
  auto lane = style.GetArrayAt(1);
  if (!lane || lane->size() != 2 || !RailNumberAt(*lane, 0, 0))
    return nullptr;
  auto program = lane->GetArrayAt(1);
  if (!program || program->size() != 163 || !RailNumberAt(*program, 0, 0) ||
      !RailNumberAt(*program, 1, 4) || !RailNumberAt(*program, 2, 1.8f) ||
      !RailBooleanAt(*program, 3, false))
    return nullptr;

  // Each open repeat is two eight-cubic semicircles and two diagonal
  // connectors. Every cubic occupies three consecutive tagged points.
  for (size_t index = 4; index < program->size(); index += 3) {
    const int opcode = index == 4 || index == 82 || index == 157 ? 0
                       : index == 79 || index == 160 ? 1 : 2;
    if (!RailNumberAt(*program, index, opcode))
      return nullptr;
    for (size_t coordinate = index + 1; coordinate <= index + 2; ++coordinate) {
      auto number = program->GetDirectObjectAt(coordinate);
      if (!number || !number->IsNumber() ||
          !(std::abs(number->GetNumber()) <= 4.001f))
        return nullptr;
    }
  }
  return program;
}

bool IsRevuInsulationProfile(const CPDF_Array& style, ByteStringView name) {
  return name == "Insulation" && ReadRevuInsulationProgram(style);
}

template <typename Project>
void EmitRevuInsulationGlyph(const CPDF_Array& program,
                             double scale,
                             RevuLinePainter& painter,
                             Project project) {
  size_t cubic_points = 0;
  for (size_t index = 4; index < program.size(); index += 3) {
    const int opcode = program.GetIntegerAt(index);
    painter.EmitCoordinates(project(program.GetFloatAt(index + 1) * scale,
                                    program.GetFloatAt(index + 2) * scale));
    if (opcode == 2) {
      if (++cubic_points % 3 == 0)
        painter.Emit("c ");
    } else {
      painter.Emit(opcode == 0 ? "m " : "l ");
    }
  }
}

bool PaintRevuInsulation(const CPDF_Array& style, RevuLinePainter& p) {
  const auto program = ReadRevuInsulationProgram(style);
  if (!program)
    return false;
  const double scale = program->GetFloatAt(2);
  const double pitch = program->GetFloatAt(1) * scale;

  // Revu paints complete cycles whose anchors lie before the endpoint. The
  // first and last curve may overhang the endpoint by part of a cycle.
  for (size_t repeat = 0; repeat * pitch < p.Length(); ++repeat) {
    const double station = repeat * pitch;
    EmitRevuInsulationGlyph(*program, scale, p, [&](double along, double across) {
      return p.Point(station + along, across);
    });
  }
  p.Emit("S ");
  return true;
}

std::optional<RevuLineProfile> ReadRevuTextProfile(const CPDF_Array& style,
                                                  ByteStringView name) {
  if (style.size() != 2 || !HasRevuPatternScaleFlag(style))
    return std::nullopt;
  const auto component = style.GetArrayAt(1);
  if (!component || component->size() != 5 ||
      !RailNumberAt(*component, 0, 0) || !RailNumberAt(*component, 1, 18) ||
      !RailNumberAt(*component, 2, -2) || !RailNumberAt(*component, 4, -2))
    return std::nullopt;
  const auto text = component->GetArrayAt(3);
  if (!text || text->size() != 6 ||
      !RailNumberAt(*text, 2, 6) || !RailBooleanAt(*text, 3, false) ||
      !RailBooleanAt(*text, 4, false) || !RailBooleanAt(*text, 5, true))
    return std::nullopt;
  const auto label = text->GetDirectObjectAt(0);
  const auto family = text->GetDirectObjectAt(1);
  if (!label || !label->IsString() || !family || !family->IsString() ||
      family->GetString() != "Helvetica")
    return std::nullopt;
  const auto glyphs = label->GetString();
  if (name == "Gas" && glyphs == "GAS")
    return RevuLineProfile::kGas;
  if (name == "Hot Water" && glyphs == "HW")
    return RevuLineProfile::kHotWater;
  return std::nullopt;
}

bool IsRevuTextResources(const CPDF_Dictionary& resources) {
  const auto proc_set = resources.GetArrayFor("ProcSet");
  const auto fonts = resources.GetDictFor("Font");
  const auto helvetica = fonts ? fonts->GetDictFor("Helv") : nullptr;
  if (resources.GetKeys().size() != 2 || !proc_set ||
      proc_set->size() != 1 || proc_set->GetByteStringAt(0) != "PDF" ||
      !fonts || fonts->GetKeys().size() != 1 || !helvetica ||
      helvetica->GetNameFor("Type") != "Font" ||
      helvetica->GetNameFor("Subtype") != "Type1" ||
      helvetica->GetNameFor("BaseFont") != "Helvetica") {
    return false;
  }
  for (const auto& key : helvetica->GetKeys()) {
    if (key != "Type" && key != "Subtype" && key != "BaseFont" &&
        key != "Name" && key != "Encoding") {
      return false;
    }
  }
  auto is_ascii_encoding = [](ByteStringView name) {
    return name == "StandardEncoding" || name == "WinAnsiEncoding" ||
           name == "MacRomanEncoding";
  };
  const auto encoding = helvetica->GetDirectObjectFor("Encoding");
  if (!encoding)
    return !helvetica->KeyExist("Encoding");
  if (encoding->IsName())
    return is_ascii_encoding(encoding->GetString().AsStringView());
  const auto definition = helvetica->GetDictFor("Encoding");
  if (!definition || definition->GetNameFor("Type") != "Encoding")
    return false;
  for (const auto& key : definition->GetKeys()) {
    if (key != "Type" && key != "BaseEncoding" && key != "Differences")
      return false;
  }
  const auto base = definition->GetNameFor("BaseEncoding");
  if (definition->KeyExist("BaseEncoding") && !is_ascii_encoding(base.AsStringView()))
    return false;
  const auto differences = definition->GetArrayFor("Differences");
  if (!differences)
    return !definition->KeyExist("Differences");
  if (differences->size() > 512)
    return false;
  int code = -1;
  for (size_t index = 0; index < differences->size(); ++index) {
    const auto value = differences->GetDirectObjectAt(index);
    if (!value)
      return false;
    if (value->IsNumber()) {
      code = value->GetInteger();
      if (code < 0 || code > 255 || value->GetNumber() != code)
        return false;
    } else {
      if (code < 0 || code > 255 || !value->IsName())
        return false;
      for (char letter : {'G', 'A', 'S', 'H', 'W'}) {
        if (code == letter && value->GetString().AsStringView() != ByteStringView(&letter, 1))
          return false;
      }
      ++code;
    }
  }
  return true;
}

// Verified 6 pt Helvetica metrics used in the original two text recipes.
constexpr double kRevuTextRun = 18;
constexpr double kRevuTextGap = 2;
constexpr double kRevuTextHalfAscent = 2.154;

double RevuTextWidth(RevuLineProfile profile) {
  return profile == RevuLineProfile::kGas ? 12.672 : 9.996;
}

template <typename Project>
void EmitRevuTextGlyph(RevuLineProfile profile,
                       double ux,
                       double uy,
                       RevuLinePainter& painter,
                       Project project) {
  const double width = RevuTextWidth(profile);
  const double direction = ux < 0 ? -1 : 1;
  const auto baseline = project(direction > 0 ? 0 : width,
                                direction * kRevuTextHalfAscent);
  for (double edge : {0., width}) {
    painter.IncludeCoordinates(project(edge, kRevuTextHalfAscent));
    painter.IncludeCoordinates(project(edge, -kRevuTextHalfAscent));
  }
  painter.Emit("q ");
  for (double value : {direction * ux, direction * uy, -direction * uy,
                       direction * ux, baseline[0] * painter.LayoutScale(),
                       baseline[1] * painter.LayoutScale()}) {
    painter.EmitNumber(value);
  }
  painter.Emit("cm BT /Helv ");
  painter.EmitNumber(6 * painter.LayoutScale());
  painter.Emit("Tf 0 0 Td ");
  painter.Emit(profile == RevuLineProfile::kGas ? "(GAS) Tj ET Q " : "(HW) Tj ET Q ");
}

bool PaintRevuText(RevuLineProfile profile,
                   const CPDF_Array& style,
                   const std::array<double, 3>& color,
                   RevuLinePainter& painter) {
  const auto component = style.GetArrayAt(1);
  if (!component)
    return false;
  const double text_width = RevuTextWidth(profile);
  const double pitch = kRevuTextRun + 2 * kRevuTextGap + text_width;
  const double length = painter.Length();
  painter.Emit("q ");
  for (double channel : color)
    painter.EmitNumber(channel);
  painter.Emit("rg ");
  for (double station = 0; station < length; station += pitch) {
    painter.EmitPoint(station, 0);
    painter.Emit("m ");
    painter.EmitPoint(std::min(station + kRevuTextRun, length), 0);
    painter.Emit("l ");
  }
  painter.Emit("S ");
  for (double left = kRevuTextRun + kRevuTextGap; left + text_width <= length; left += pitch) {
    EmitRevuTextGlyph(profile, painter.Ux(), painter.Uy(), painter,
                      [&](double along, double across) {
                        return painter.Point(left + along, across);
                      });
  }
  painter.Emit("Q ");
  return true;
}

// The two allowed labels share the 6 pt Helvetica position and unchanged font
// resource. This compares effective positions, regardless of whether the
// matrix's translation or the PDF text origin carries the baseline offset.
bool SameRevuTextOperators(CPDF_SimpleParser& actual,
                           CPDF_SimpleParser& generated) {
  auto read_number = [](ByteStringView token, double& number) {
    if (token.IsEmpty())
      return false;
    const char* begin = token.unterminated_c_str();
    const char* end = begin + token.GetLength();
    auto [last, error] = std::from_chars(begin, end, number, std::chars_format::fixed);
    return error == std::errc() && last == end && std::isfinite(number) &&
           std::abs(number) <= 100000;
  };
  struct LabelTransform {
    std::array<double, 4> basis;
    std::array<double, 2> baseline;
    ByteStringView label;
    double size;
  };
  auto read_label = [&](CPDF_SimpleParser& parser, LabelTransform& transform) {
    std::array<double, 6> matrix;
    for (double& value : matrix) {
      if (!read_number(parser.GetWord(), value))
        return false;
    }
    double x, y, size;
    if (parser.GetWord() != "cm" || parser.GetWord() != "BT" ||
        parser.GetWord() != "/Helv" || !read_number(parser.GetWord(), size) ||
        size < 6 * kRevuMinimumStrokeWidth || size > 6 * kRevuMaximumStrokeWidth ||
        parser.GetWord() != "Tf" ||
        !read_number(parser.GetWord(), x) || !read_number(parser.GetWord(), y) ||
        parser.GetWord() != "Td")
      return false;
    const auto label = parser.GetWord();
    if ((label != "(GAS)" && label != "(HW)") || parser.GetWord() != "Tj" ||
        parser.GetWord() != "ET" || parser.GetWord() != "Q")
      return false;
    transform = {{matrix[0], matrix[1], matrix[2], matrix[3]},
                 {matrix[0] * x + matrix[2] * y + matrix[4],
                  matrix[1] * x + matrix[3] * y + matrix[5]}, label, size};
    return true;
  };
  bool text_scope = false;
  for (auto expected = generated.GetWord(); !expected.IsEmpty(); expected = generated.GetWord()) {
    const auto found = actual.GetWord();
    if (expected == "q" && found == "q") {
      if (!text_scope) {
        text_scope = true;
        continue;
      }
      LabelTransform a, b;
      if (!read_label(actual, a) || !read_label(generated, b) || a.label != b.label ||
          std::abs(a.size - b.size) > kRailPositionTolerance ||
          !std::equal(a.basis.begin(), a.basis.end(), b.basis.begin(),
                      [](double x, double y) { return std::abs(x - y) < 0.00015; }) ||
          !std::equal(a.baseline.begin(), a.baseline.end(), b.baseline.begin(),
                      [](double x, double y) { return std::abs(x - y) <= kRailPositionTolerance; }))
        return false;
    } else if (expected == "Q" && found == "Q") {
      text_scope = false;
    } else if (expected != found) {
      double a, b;
      if (!read_number(found, a) || !read_number(expected, b) ||
          std::abs(a - b) > kRailPositionTolerance)
        return false;
    }
  }
  return !text_scope && actual.GetWord().IsEmpty();
}

bool IsTextRevuProfile(RevuLineProfile profile) {
  return profile == RevuLineProfile::kGas || profile == RevuLineProfile::kHotWater;
}

std::optional<RevuLineProfile> ReadRevuLineProfile(const CPDF_Dictionary& annotation,
                                                   const CPDF_Array& style) {
  if (const auto rail = ReadRevuRailProfile(annotation))
    return rail;
  const bool polyline = annotation.GetNameFor("Subtype") == "PolyLine";
  if ((!polyline || annotation.KeyExist("PitchRun")) &&
      GetMarkupNumber(annotation, "PitchRun") != 12)
    return std::nullopt;
  if ((!polyline || annotation.KeyExist("SlopeType")) &&
      GetMarkupNumber(annotation, "SlopeType") != 0)
    return std::nullopt;
  const auto name = annotation.GetByteStringFor("LineStyleName");
  if (const auto graphic = ReadRevuGraphicProfile(style, name.AsStringView()))
    return graphic;
  if (IsRevuInsulationProfile(style, name.AsStringView()))
    return RevuLineProfile::kInsulation;
  return ReadRevuTextProfile(style, name.AsStringView());
}

std::optional<RevuLineAppearance> BuildRevuLineAppearance(
    RevuLineProfile profile, const CPDF_Array& style,
    const std::array<double, 4>& ends, const std::array<double, 3>& color,
    double width, double layout_scale) {
  if (!IsRevuPatternScale(layout_scale) ||
      !std::all_of(ends.begin(), ends.end(), [](double coordinate) {
        return std::isfinite(coordinate) && std::abs(coordinate) <= kRailMaxCoordinate;
      }))
    return std::nullopt;
  const double page_length = std::hypot(ends[2] - ends[0], ends[3] - ends[1]);
  const double length = page_length / layout_scale;
  const double minimum = profile == RevuLineProfile::kRoad ||
                         profile == RevuLineProfile::kTracks ? 6 : 1;
  if (length < minimum || length > kRailMaxLength || page_length > kRailMaxLength)
    return std::nullopt;

  const std::array<double, 4> layout_ends{ends[0] / layout_scale, ends[1] / layout_scale,
                                         ends[2] / layout_scale, ends[3] / layout_scale};
  RevuLinePainter painter(layout_ends, length, width, layout_scale);
  for (double component : color)
    painter.EmitNumber(component);
  painter.Emit("RG ");
  painter.EmitNumber(width);
  painter.Emit("w ");
  if (profile == RevuLineProfile::kFenceCircle ||
      profile == RevuLineProfile::kFenceSquare || profile == RevuLineProfile::kZigZag) {
    if (!PaintRevuGraphic(profile, style, painter))
      return std::nullopt;
    return painter.Finish();
  }
  if (profile == RevuLineProfile::kInsulation) {
    if (!PaintRevuInsulation(style, painter))
      return std::nullopt;
    return painter.Finish();
  }
  if (IsTextRevuProfile(profile)) {
    if (!PaintRevuText(profile, style, color, painter))
      return std::nullopt;
    return painter.Finish();
  }

  auto point = [&](double along, double across, ByteStringView op) {
    painter.EmitPoint(along, across);
    painter.Emit(op);
  };
  auto rail = [&](double across) {
    point(0, across, "m ");
    point(length, across, "l S ");
  };
  rail(-3);
  if (profile == RevuLineProfile::kRoad) {
    for (double along = 0; along < length; along += 6) {
      point(along, 0, "m ");
      point(std::min(along + 3, length), 0, "l ");
    }
    painter.Emit("S ");
  } else if (profile == RevuLineProfile::kTracks) {
    for (double along = 4; along < length; along += 8) {
      point(along, -4, "m ");
      point(along, 4, "l ");
    }
    painter.Emit("S ");
  }
  rail(3);
  return painter.Finish();
}

using RevuPathPoint = std::array<double, 2>;

struct RevuPolylineEdge {
  RevuPathPoint start;
  RevuPathPoint end;
  double begin;
  double finish;
  double ux;
  double uy;

  RevuPathPoint Point(double station, double offset) const {
    const double along = station - begin;
    return {start[0] + along * ux + offset * uy,
            start[1] + along * uy - offset * ux};
  }
};

using RevuPolylineEdges = std::vector<RevuPolylineEdge>;

RevuPolylineEdges ReadRevuPolylineEdges(pdfium::span<const double> coordinates,
                                        double layout_scale) {
  if (coordinates.size() < 4 || coordinates.size() % 2 ||
      coordinates.size() > kMaxRevuPolylineVertices * 2 ||
      !IsRevuPatternScale(layout_scale) ||
      !std::all_of(coordinates.begin(), coordinates.end(), [](double value) {
        return std::isfinite(value) && std::abs(value) <= kRailMaxCoordinate;
      })) {
    return {};
  }

  RevuPolylineEdges edges;
  edges.reserve(coordinates.size() / 2 - 1);
  double station = 0;
  for (size_t i = 2; i < coordinates.size(); i += 2) {
    const RevuPathPoint start{coordinates[i - 2] / layout_scale, coordinates[i - 1] / layout_scale};
    const RevuPathPoint end{coordinates[i] / layout_scale, coordinates[i + 1] / layout_scale};
    const double dx = end[0] - start[0];
    const double dy = end[1] - start[1];
    const double length = std::hypot(dx, dy);
    if (length < 0.001 || station + length > kRailMaxLength ||
        (station + length) * layout_scale > kRailMaxLength)
      return {};
    edges.push_back({start, end, station, station + length, dx / length, dy / length});
    station += length;
  }
  return edges;
}

const RevuPolylineEdge& RevuEdgeAt(const RevuPolylineEdges& edges,
                                 double station) {
  const auto edge = std::upper_bound(
      edges.begin(), edges.end(), station,
      [](double value, const RevuPolylineEdge& segment) {
        return value < segment.finish;
      });
  return edge == edges.end() ? edges.back() : *edge;
}

void EmitRevuPolylineSpan(const RevuPolylineEdges& edges,
                          double start,
                          double finish,
                          RevuLinePainter& painter) {
  painter.EmitCoordinates(RevuEdgeAt(edges, start).Point(start, 0));
  painter.Emit("m ");
  for (const auto& edge : edges) {
    if (edge.finish > start && edge.finish < finish) {
      painter.EmitCoordinates(edge.end);
      painter.Emit("l ");
    }
  }
  painter.EmitCoordinates(RevuEdgeAt(edges, finish).Point(finish, 0));
  painter.Emit("l ");
}

bool EmitRevuPolylineRail(const RevuPolylineEdges& edges,
                           double offset,
                           RevuLinePainter& painter) {
  painter.EmitCoordinates(edges.front().Point(0, offset));
  painter.Emit("m ");
  for (size_t i = 1; i < edges.size(); ++i) {
    const auto& first = edges[i - 1];
    const auto& second = edges[i];
    const double sum = 1 + first.ux * second.ux + first.uy * second.uy;
    if (sum <= 0.001)
      return false;
    const double x = offset * (first.uy + second.uy) / sum;
    const double y = -offset * (first.ux + second.ux) / sum;
    if (std::hypot(x, y) > std::abs(offset) * 10)
      return false;
    painter.EmitCoordinates({second.start[0] + x, second.start[1] + y});
    painter.Emit("l ");
  }
  painter.EmitCoordinates(edges.back().Point(edges.back().finish, offset));
  painter.Emit("l S ");
  return true;
}

bool PaintRevuPolylineFence(const CPDF_Array& style,
                            const RevuPolylineEdges& edges,
                            RevuLinePainter& painter) {
  const auto component = style.GetArrayAt(1);
  const auto shape = component->GetArrayAt(2);
  const double run = component->GetFloatAt(1);
  const double lead = shape->GetFloatAt(0);
  const double pitch = run + lead + shape->GetFloatAt(1);
  const double length = edges.back().finish;
  double station = 0;
  for (; station + pitch <= length; station += pitch) {
    const double begin = station + run;
    const double finish = station + pitch;
    EmitRevuPolylineSpan(edges, station, begin, painter);
    painter.Emit("S ");
    const double center = begin + lead;
    const auto& incoming = RevuEdgeAt(edges, begin);
    const auto& edge = RevuEdgeAt(edges, center);
    const double bend = incoming.finish;
    if (bend < center) {
      const auto& outgoing = RevuEdgeAt(edges, bend);
      if (outgoing.finish < finish)
        return false;
      // A bend before the glyph's center shifts the whole glyph onto the
      // chord of the original interval. The glyph itself is never scaled.
      const auto start = incoming.Point(begin, 0);
      const auto end = outgoing.Point(finish, 0);
      const double dx = end[0] - start[0];
      const double dy = end[1] - start[1];
      const double chord = std::hypot(dx, dy);
      if (chord < 0.001)
        return false;
      const double ux = dx / chord;
      const double uy = dy / chord;
      EmitRevuGraphicShape(*shape, center, painter,
                           [&](double along, double across) -> RevuPathPoint {
        const double distance = along - center + (bend - begin) + lead;
        return {start[0] + (distance * ux) + (across * uy),
                start[1] + (distance * uy) - (across * ux)};
      });
    } else {
      EmitRevuGraphicShape(*shape, center, painter, [&](double along, double across) {
        return edge.Point(along, across);
      });
    }
    painter.Emit("h ");
  }
  if (station < length) {
    EmitRevuPolylineSpan(edges, station, std::min(station + run, length), painter);
    if (station + run <= length)
      painter.Emit("S ");
  }
  painter.Emit("S ");
  return true;
}

void PaintRevuPolylineZigzag(const CPDF_Array& style,
                             const RevuPolylineEdges& edges,
                             RevuLinePainter& painter) {
  const auto shape = style.GetArrayAt(1)->GetArrayAt(1);
  const double lead = shape->GetFloatAt(0);
  const double pitch = lead + shape->GetFloatAt(1);
  for (const auto& edge : edges) {
    double station = edge.begin;
    for (; station + pitch <= edge.finish; station += pitch) {
      EmitRevuGraphicShape(*shape, station + lead, painter,
                           [&](double along, double across) {
                             return edge.Point(along, across);
                           });
    }
    if (station < edge.finish)
      EmitRevuPolylineSpan(edges, station, edge.finish, painter);
  }
  painter.Emit("S ");
}

bool PaintRevuPolylineInsulation(const CPDF_Array& style,
                                 const RevuPolylineEdges& edges,
                                 RevuLinePainter& painter) {
  const auto program = ReadRevuInsulationProgram(style);
  if (!program)
    return false;
  const double scale = program->GetFloatAt(2);
  const double pitch = program->GetFloatAt(1) * scale;
  const double length = edges.back().finish;
  for (size_t index = 0; index * pitch < length; ++index) {
    const double station = index * pitch;
    const auto anchor = RevuEdgeAt(edges, station).Point(station, 0);
    // At a bend the repeat keeps its original anchor and takes the direction
    // at its advancing end. This preserves whole, unskewed curve motifs.
    const auto& tangent = RevuEdgeAt(edges, station + pitch);
    EmitRevuInsulationGlyph(*program, scale, painter,
                            [&](double along, double across) -> RevuPathPoint {
      return {anchor[0] + along * tangent.ux + across * tangent.uy,
              anchor[1] + along * tangent.uy - across * tangent.ux};
    });
  }
  painter.Emit("S ");
  return true;
}

bool PaintRevuPolylineText(RevuLineProfile profile,
                            const std::array<double, 3>& color,
                            const RevuPolylineEdges& edges,
                            RevuLinePainter& painter) {
  const double width = RevuTextWidth(profile);
  const double length = edges.back().finish;
  std::vector<double> labels;
  painter.Emit("q ");
  for (double channel : color)
    painter.EmitNumber(channel);
  painter.Emit("rg ");
  for (double station = 0; station < length;) {
    EmitRevuPolylineSpan(edges, station, std::min(station + kRevuTextRun, length), painter);
    double label = station + kRevuTextRun + kRevuTextGap;
    // Revu advances by a full glyph width whenever a corner would split
    // the label. The next dash continues from the moved label.
    while (label + width <= length && label + width > RevuEdgeAt(edges, label).finish)
      label += width;
    if (label + width > length)
      break;
    labels.push_back(label);
    station = label + width + kRevuTextGap;
  }
  painter.Emit("S ");
  for (double start : labels) {
    const auto& edge = RevuEdgeAt(edges, start);
    EmitRevuTextGlyph(profile, edge.ux, edge.uy, painter,
                      [&](double along, double across) {
                        return edge.Point(start + along, across);
                      });
  }
  painter.Emit("Q ");
  return true;
}

std::optional<RevuLineAppearance> BuildRevuPolylineAppearance(
    RevuLineProfile profile, const CPDF_Array& style,
    pdfium::span<const double> coordinates,
    const std::array<double, 3>& color, double width, double layout_scale) {
  const auto edges = ReadRevuPolylineEdges(coordinates, layout_scale);
  if (edges.empty())
    return std::nullopt;
  const auto& edge = edges.front();
  const double length = edges.back().finish;
  RevuLinePainter painter({edge.start[0], edge.start[1], edge.end[0], edge.end[1]},
                         edge.finish, width, layout_scale);
  for (double component : color)
    painter.EmitNumber(component);
  painter.Emit("RG ");
  painter.EmitNumber(width);
  painter.Emit("w ");

  if (profile == RevuLineProfile::kFenceCircle || profile == RevuLineProfile::kFenceSquare) {
    if (!PaintRevuPolylineFence(style, edges, painter))
      return std::nullopt;
  } else if (profile == RevuLineProfile::kZigZag) {
    PaintRevuPolylineZigzag(style, edges, painter);
  } else if (profile == RevuLineProfile::kInsulation) {
    if (!PaintRevuPolylineInsulation(style, edges, painter))
      return std::nullopt;
  } else if (IsTextRevuProfile(profile)) {
    if (!PaintRevuPolylineText(profile, color, edges, painter))
      return std::nullopt;
  } else {
    if (!EmitRevuPolylineRail(edges, 3, painter))
      return std::nullopt;
    if (profile == RevuLineProfile::kRoad) {
      for (double station = 0; station < length; station += 6) {
        EmitRevuPolylineSpan(edges, station, std::min(station + 3, length), painter);
      }
      painter.Emit("S ");
    } else if (profile == RevuLineProfile::kTracks) {
      for (double station = 4; station < length; station += 8) {
        const auto& tangent = RevuEdgeAt(edges, station);
        painter.EmitCoordinates(tangent.Point(station, -4));
        painter.Emit("m ");
        painter.EmitCoordinates(tangent.Point(station, 4));
        painter.Emit("l ");
      }
      painter.Emit("S ");
    }
    if (!EmitRevuPolylineRail(edges, -3, painter))
      return std::nullopt;
  }
  return painter.Finish();
}

bool SameRevuLineAppearance(const CPDF_Stream& stream,
                            const ByteString& expected, RevuLineProfile profile) {
  const auto form = stream.GetDict();
  if (form->KeyExist("DecodeParms") || stream.GetRawSize() > kMaxRevuAppearanceBytes)
    return false;
  auto stream_data = pdfium::MakeRetain<CPDF_StreamAcc>(pdfium::WrapRetain(&stream));
  stream_data->LoadAllDataRaw();
  auto bytes = stream_data->GetSpan();
  if (bytes.empty())
    return false;
  std::vector<uint8_t> inflated;
  if (form->KeyExist("Filter")) {
    if (form->GetNameFor("Filter") != "FlateDecode")
      return false;
    // A normal appearance does not need a general PDF filter pipeline here.
    // Bound the Flate output before allocating or reading the token stream.
    inflated.resize(kMaxRevuAppearanceBytes);
    uLongf decoded_size = inflated.size();
    uLong consumed = bytes.size();
    if (uncompress2(inflated.data(), &decoded_size, bytes.data(), &consumed) != Z_OK ||
        consumed != bytes.size())
      return false;
    bytes = pdfium::span(inflated).first(decoded_size);
  }
  CPDF_SimpleParser actual(bytes);
  CPDF_SimpleParser generated(expected.unsigned_span());
  if (IsTextRevuProfile(profile))
    return SameRevuTextOperators(actual, generated);
  auto read = [](ByteStringView token, double& number) {
    const char* begin = token.unterminated_c_str();
    const char* end = begin + token.GetLength();
    auto [last, error] = std::from_chars(begin, end, number, std::chars_format::fixed);
    return error == std::errc() && last == end && std::isfinite(number);
  };
  for (auto target = generated.GetWord(); !target.IsEmpty(); target = generated.GetWord()) {
    auto original = actual.GetWord();
    if (original == target)
      continue;
    double a, b;
    if (original.IsEmpty() || !read(original, a) || !read(target, b) ||
        std::abs(a - b) > kRailPositionTolerance)
      return false;
  }
  return actual.GetWord().IsEmpty();
}

struct RevuStyledAppearanceSource {
  RevuLineProfile profile;
  RetainPtr<const CPDF_Array> components;
  RetainPtr<const CPDF_Dictionary> appearances;
  RetainPtr<const CPDF_Stream> normal;
  double width;
  std::array<double, 3> color;
  std::array<double, 4> box;
  double offset_x;
  double offset_y;
  double layout_scale = 1;
};

std::optional<RevuStyledAppearanceSource> ReadRevuStyledAppearance(
    const CPDF_Dictionary& annotation) {
  for (const char* key : {"AS", "LE", "LES", "IC", "BE", "Cap", "CP", "CO", "LL",
                          "LLE", "LLO", "Border", "IT", "RT", "ExData", "BM", "ca"}) {
    if (annotation.KeyExist(key))
      return std::nullopt;
  }
  if (annotation.KeyExist("CA") && GetMarkupNumber(annotation, "CA") != 1)
    return std::nullopt;

  auto components = annotation.GetArrayFor("LineStyle");
  if (!components)
    return std::nullopt;
  auto profile = ReadRevuLineProfile(annotation, *components);
  auto border = annotation.GetDictFor("BS");
  auto appearances = annotation.GetDictFor("AP");
  auto normal = appearances && appearances->GetKeys().size() == 1
                    ? appearances->GetStreamFor("N") : nullptr;
  if (!profile || !border || border->GetNameFor("S") != "S" || border->KeyExist("D") || !normal)
    return std::nullopt;
  const double width = GetMarkupNumber(*border, "W");
  if (!IsRevuPatternScale(width))
    return std::nullopt;

  auto form = normal->GetDict();
  if (form->GetNameFor("Type") != "XObject" || form->GetNameFor("Subtype") != "Form" ||
      GetMarkupNumber(*form, "FormType") != 1)
    return std::nullopt;
  for (const auto& key : form->GetKeys()) {
    if (key != "Type" && key != "Subtype" && key != "FormType" && key != "BBox" &&
        key != "Matrix" && key != "Resources" && key != "Length" && key != "Filter")
      return std::nullopt;
  }
  auto resources = form->GetDictFor("Resources");
  auto proc_set = resources ? resources->GetArrayFor("ProcSet") : nullptr;
  if (IsTextRevuProfile(*profile)) {
    if (!resources || !IsRevuTextResources(*resources))
      return std::nullopt;
  } else if (!proc_set || resources->GetKeys().size() != 1 || proc_set->size() != 1 ||
             proc_set->GetByteStringAt(0) != "PDF") {
    return std::nullopt;
  }

  std::array<double, 3> color;
  std::array<double, 4> rectangle, box;
  std::array<double, 6> matrix;
  if (!ReadRailNumbers(annotation.GetArrayFor("C").Get(), color) ||
      !std::all_of(color.begin(), color.end(), [](double value) { return value >= 0 && value <= 1; }) ||
      !ReadRailNumbers(annotation.GetArrayFor("Rect").Get(), rectangle) ||
      !ReadRailNumbers(form->GetArrayFor("BBox").Get(), box) ||
      !ReadRailNumbers(form->GetArrayFor("Matrix").Get(), matrix) ||
      box[0] >= box[2] || box[1] >= box[3] ||
      matrix[0] != 1 || matrix[1] != 0 || matrix[2] != 0 || matrix[3] != 1 ||
      std::abs(matrix[4] + box[0]) > kRailPositionTolerance ||
      std::abs(matrix[5] + box[1]) > kRailPositionTolerance)
    return std::nullopt;
  const double offset_x = box[0] - rectangle[0];
  const double offset_y = box[1] - rectangle[1];
  if (std::abs(rectangle[2] + offset_x - box[2]) > kRailPositionTolerance ||
      std::abs(rectangle[3] + offset_y - box[3]) > kRailPositionTolerance)
    return std::nullopt;
  return RevuStyledAppearanceSource{*profile, components, appearances, normal, width, color,
                                    box, offset_x, offset_y};
}

bool MatchesRevuStyledAppearance(const RevuStyledAppearanceSource& source,
                                  const RevuLineAppearance& appearance) {
  if (!SameRevuLineAppearance(*source.normal, appearance.operators, source.profile))
    return false;
  const auto& box = source.box;
  const auto& bounds = appearance.path_bounds;
  const double radius = source.width / 2;
  return box[0] <= bounds.left - radius + kRailPositionTolerance &&
         box[1] <= bounds.bottom - radius + kRailPositionTolerance &&
         box[2] >= bounds.right + radius - kRailPositionTolerance &&
         box[3] >= bounds.top + radius - kRailPositionTolerance;
}

std::optional<RevuLineAppearance> BuildRevuStyledAppearance(
    const RevuStyledAppearanceSource& source,
    bool polyline,
    pdfium::span<const double> points) {
  if (polyline) {
    return BuildRevuPolylineAppearance(source.profile, *source.components, points,
                                       source.color, source.width, source.layout_scale);
  }
  if (points.size() != 4)
    return std::nullopt;
  return BuildRevuLineAppearance(source.profile, *source.components,
                                  {points[0], points[1], points[2], points[3]},
                                  source.color, source.width, source.layout_scale);
}

bool ResolveRevuPatternScale(const CPDF_Dictionary& annotation,
                              RevuStyledAppearanceSource& source,
                              bool polyline,
                              const CPDF_Array& coordinates,
                              pdfium::span<double> form_points) {
  if (!ReadRevuPathCoordinates(coordinates, source.offset_x, source.offset_y, form_points))
    return false;

  const double recorded_scale = GetMarkupNumber(annotation, kRevuCapturedPatternScale);
  const double inferred_from_width = RailBooleanAt(*source.components, 0, true) ? source.width : 1;
  const std::array<double, 3> candidates{recorded_scale, 1, inferred_from_width};
  for (size_t i = 0; i < candidates.size(); ++i) {
    const double scale = candidates[i];
    if (!IsRevuPatternScale(scale) ||
        (i > 0 && scale == candidates[0]) ||
        (i == 2 && scale == candidates[1]))
      continue;
    source.layout_scale = scale;
    const auto appearance = BuildRevuStyledAppearance(source, polyline, form_points);
    if (appearance && MatchesRevuStyledAppearance(source, *appearance))
      return true;
  }
  return false;
}

double StyledStrokePadding(double width, pdfium::span<const double> points) {
  const double radius = width / 2;
  double padding = 5 + radius;
  for (size_t i = 2; i + 3 < points.size(); i += 2) {
    const double ax = points[i] - points[i - 2];
    const double ay = points[i + 1] - points[i - 1];
    const double bx = points[i + 2] - points[i];
    const double by = points[i + 3] - points[i + 1];
    const double length = std::hypot(ax, ay) * std::hypot(bx, by);
    if (length <= 0)
      continue;
    const double half_angle_cosine = std::sqrt(std::max(0.01, (1 + (ax * bx + ay * by) / length) / 2));
    padding = std::max(padding, 1 + radius / half_angle_cosine);
  }
  return padding;
}

bool SaveRevuStyledAppearance(IPDF_Page* page,
                              CPDF_Dictionary& annotation,
                              const RevuStyledAppearanceSource& source,
                              const RevuLineAppearance& updated,
                              const char* geometry_key,
                              pdfium::span<const double> points,
                              bool retain_bounds = false) {
  CFX_FloatRect box_out;
  if (!retain_bounds) {
    const float padding = static_cast<float>(StyledStrokePadding(source.width, points));
    const auto& bounds = updated.path_bounds;
    box_out = CFX_FloatRect(bounds.left - padding, bounds.bottom - padding,
                            bounds.right + padding, bounds.top + padding);
    if (box_out.left < -kRailMaxCoordinate || box_out.bottom < -kRailMaxCoordinate ||
        box_out.right > kRailMaxCoordinate || box_out.top > kRailMaxCoordinate)
      return false;
  }
  auto* document = page ? page->GetDocument() : nullptr;
  auto replacement = ToDictionary(source.appearances->Clone());
  auto stream = ToStream(source.normal->Clone());
  if (!document || !replacement || !stream)
    return false;
  if (!retain_bounds) {
    auto stream_dictionary = stream->GetMutableDict();
    stream_dictionary->SetRectFor("BBox", box_out);
    stream_dictionary->SetMatrixFor("Matrix", CFX_Matrix(1, 0, 0, 1, -box_out.left, -box_out.bottom));
  }
  stream->SetDataAndRemoveFilter(updated.operators.unsigned_span());
  replacement->SetNewFor<CPDF_Reference>("N", document, document->AddIndirectObject(stream));
  if (geometry_key) {
    auto endpoints = annotation.SetNewFor<CPDF_Array>(geometry_key);
    for (double coordinate : points)
      endpoints->AppendNew<CPDF_Number>(static_cast<float>(coordinate));
  }
  if (!retain_bounds)
    annotation.SetRectFor("Rect", box_out);
  annotation.SetFor("AP", std::move(replacement));
  if (source.layout_scale != 1) {
    annotation.SetNewFor<CPDF_Number>(kRevuCapturedPatternScale,
                                      static_cast<float>(source.layout_scale));
  } else if (annotation.KeyExist(kRevuCapturedPatternScale)) {
    annotation.RemoveFor(kRevuCapturedPatternScale);
  }
  return true;
}

}  // namespace

// Return the physical pattern scale only after the source appearance agrees
// with its native text recipe. A similarly named third-party style is distinct.
extern "C" FPDF_EXPORT float FPDF_CALLCONV
FPDFAnnot_GetLypdfRevuTextScale(FPDF_ANNOTATION handle) {
  auto* context = CPDFAnnotContextFromFPDFAnnotation(handle);
  if (!context || !pdfium::IsAuthed())
    return 0;
  const auto* dict = context->GetAnnotDict();
  auto source = ReadRevuStyledAppearance(*dict);
  if (!source || !IsTextRevuProfile(source->profile))
    return 0;
  const bool poly = dict->GetNameFor("Subtype") == "PolyLine";
  const auto points = dict->GetArrayFor(poly ? "Vertices" : "L");
  if (!points || points->size() < 4 || points->size() > 16384 || points->size() % 2)
    return 0;
  std::vector<double> projected(points->size());
  return ResolveRevuPatternScale(*dict, *source, poly, *points, projected)
             ? static_cast<float>(source->layout_scale) : 0;
}

// Check the current component definition before reusing a saved outline after
// another editor has regenerated the appearance or moved its vertices.
extern "C" FPDF_EXPORT FPDF_BOOL FPDF_CALLCONV
FPDFAnnot_MatchesLypdfTextLinePattern(FPDF_ANNOTATION handle, FPDF_WIDESTRING label,
                                     FPDF_BYTESTRING family, float em, float spacing,
                                     FPDF_BOOL dashed) {
  auto* context = CPDFAnnotContextFromFPDFAnnotation(handle);
  if (!context || !pdfium::IsAuthed() || !label || !family)
    return false;
  const auto recipe = context->GetAnnotDict()->GetArrayFor("LineStyle");
  if (!recipe || recipe->size() != 2 || !RailBooleanAt(*recipe, 0, false))
    return false;
  const auto row = recipe->GetArrayAt(1);
  const size_t word_index = dashed ? 7 : 3;
  if (!row || row->size() != word_index + 2 || !RailNumberAt(*row, 0, 0))
    return false;
  auto matches_number = [](const CPDF_Array& a, size_t i, float value) {
    const auto number = a.GetDirectObjectAt(i);
    return number && number->IsNumber() &&
           std::abs(number->GetNumber() - value) <= 0.001f;
  };
  const float gap = std::min(em / 3, spacing / 6);
  const float run = spacing - 2 * gap;
  for (size_t i = 1; i + 1 < word_index; ++i) {
    if (!matches_number(*row, i, dashed ? (i % 2 ? run / 4 : -run / 8) : run))
      return false;
  }
  const auto word = row->GetArrayAt(word_index);
  if (!word || word->size() != 6 || !matches_number(*row, word_index - 1, -gap) ||
      !matches_number(*row, word_index + 1, -gap) || !matches_number(*word, 2, em) ||
      !RailBooleanAt(*word, 3, false) || !RailBooleanAt(*word, 4, false) ||
      !RailBooleanAt(*word, 5, true))
    return false;
  const auto text = word->GetDirectObjectAt(0);
  const auto font = word->GetDirectObjectAt(1);
  return text && text->IsString() && font && font->IsString() &&
         text->GetUnicodeText() == UNSAFE_BUFFERS(WideStringFromFPDFWideString(label)) &&
         font->GetString() == family;
}

// Attach one reusable vector glyph to the normal appearance and describe
// the repeat separately for editors that understand component line styles.
extern "C" FPDF_EXPORT FPDF_BOOL FPDF_CALLCONV
FPDFAnnot_SetLypdfTextLinePattern(FPDF_ANNOTATION handle,
                                 FPDF_WIDESTRING label,
                                 FPDF_BYTESTRING family,
                                 float em, float spacing, FPDF_BOOL dashed,
                                 FPDF_BYTESTRING glyph_ops,
                                 float glyph_width, float glyph_height) {
  auto* context = CPDFAnnotContextFromFPDFAnnotation(handle);
  if (!context || !pdfium::IsAuthed() || !label || !family || !glyph_ops ||
      !std::isfinite(em) || em <= 0 || em > 256 || !std::isfinite(spacing) ||
      spacing <= 0 || spacing > 10000 || !std::isfinite(glyph_width) ||
      glyph_width <= 0 || glyph_width > 512 || !std::isfinite(glyph_height) ||
      glyph_height <= 0 || glyph_height > 8)
    return false;
  const auto text = UNSAFE_BUFFERS(WideStringFromFPDFWideString(label));
  ByteString operations(glyph_ops);
  if (text.IsEmpty() || text.GetLength() > 128 || operations.IsEmpty() ||
      operations.GetLength() > 1024 * 1024)
    return false;
  auto dict = context->GetMutableAnnotDict();
  auto ap = dict->GetMutableDictFor("AP");
  auto normal = ap ? ap->GetMutableStreamFor("N") : nullptr;
  auto* doc = context->GetPage()->GetDocument();
  if (!normal || !doc)
    return false;
  auto form = doc->New<CPDF_Dictionary>();
  form->SetNewFor<CPDF_Name>("Type", "XObject");
  form->SetNewFor<CPDF_Name>("Subtype", "Form");
  form->SetRectFor("BBox", CFX_FloatRect(-0.01f, -glyph_height / 2 - 0.01f,
                                        glyph_width + 0.01f, glyph_height / 2 + 0.01f));
  auto glyph = doc->NewIndirect<CPDF_Stream>(std::move(form));
  glyph->SetData(operations.unsigned_span());
  normal->GetMutableDict()->GetOrCreateDictFor("Resources")->GetOrCreateDictFor("XObject")
      ->SetNewFor<CPDF_Reference>("LYGlyph", doc, glyph->GetObjNum());

  const float gap = std::min(em / 3, spacing / 6);
  const float run = spacing - 2 * gap;
  auto recipe = doc->New<CPDF_Array>();
  recipe->AppendNew<CPDF_Boolean>(false);
  auto row = recipe->AppendNew<CPDF_Array>();
  row->AppendNew<CPDF_Number>(0);
  if (dashed) {
    for (int i = 0; i < 3; ++i) {
      if (i)
        row->AppendNew<CPDF_Number>(-run / 8);
      row->AppendNew<CPDF_Number>(run / 4);
    }
  } else {
    row->AppendNew<CPDF_Number>(run);
  }
  row->AppendNew<CPDF_Number>(-gap);
  auto word = row->AppendNew<CPDF_Array>();
  word->AppendNew<CPDF_String>(text.AsStringView());
  word->AppendNew<CPDF_String>(ByteString(family));
  word->AppendNew<CPDF_Number>(em);
  word->AppendNew<CPDF_Boolean>(false);
  word->AppendNew<CPDF_Boolean>(false);
  word->AppendNew<CPDF_Boolean>(true);
  row->AppendNew<CPDF_Number>(-gap);
  dict->SetFor("LineStyle", std::move(recipe));
  dict->RemoveFor(kRevuCapturedPatternScale);
  return true;
}

extern "C" FPDF_EXPORT FPDF_BOOL FPDF_CALLCONV
FPDFAnnot_SetLypdfStyledLineEndpoints(FPDF_ANNOTATION handle,
                                    const FS_POINTF* start,
                                    const FS_POINTF* end) {
  // A null pair probes compatibility without modifying the source annotation.
  auto* context = CPDFAnnotContextFromFPDFAnnotation(handle);
  if (!context || ((start == nullptr) != (end == nullptr)) ||
      !FPDFAnnot_TranslateLypdfStyledLine(handle, 0, 0))
    return false;
  auto annotation = context->GetMutableAnnotDict();
  if (annotation->GetNameFor("Subtype") != "Line")
    return false;
  auto source = ReadRevuStyledAppearance(*annotation);
  const auto coordinates = annotation->GetArrayFor("L");
  std::array<double, 4> line;
  std::array<double, 4> form_points;
  if (!source || !coordinates || !ReadRailNumbers(coordinates.Get(), line) ||
      !ResolveRevuPatternScale(*annotation, *source, false, *coordinates, form_points)) {
    return false;
  }
  if (!start)
    return true;

  const std::array<double, 4> requested{start->x, start->y, end->x, end->y};
  if (requested == line)
    return true;
  const auto updated = BuildRevuStyledAppearance(*source, false, requested);
  return updated &&
         SaveRevuStyledAppearance(context->GetPage(), *annotation, *source, *updated, "L", requested);
}

extern "C" FPDF_EXPORT FPDF_BOOL FPDF_CALLCONV
FPDFAnnot_SetLypdfStyledPolylineVertices(FPDF_ANNOTATION handle,
                                        const FS_POINTF* vertices,
                                        size_t count) {
  // A null array with zero count probes the existing PDF without mutation.
  auto* context = CPDFAnnotContextFromFPDFAnnotation(handle);
  if (!context || (vertices == nullptr) != (count == 0) ||
      count > kMaxRevuPolylineVertices ||
      !FPDFAnnot_TranslateLypdfStyledLine(handle, 0, 0))
    return false;
  auto annotation = context->GetMutableAnnotDict();
  if (annotation->GetNameFor("Subtype") != "PolyLine")
    return false;
  auto source = ReadRevuStyledAppearance(*annotation);
  const auto coordinates = annotation->GetArrayFor("Vertices");
  if (!source || !coordinates || (vertices && count != coordinates->size() / 2))
    return false;
  std::vector<double> form_points(coordinates->size());
  if (!ResolveRevuPatternScale(*annotation, *source, true, *coordinates, form_points))
    return false;
  if (!vertices)
    return true;

  // SAFETY: callers provide count FS_POINTF values, bounded above and checked
  // against the original number of vertices.
  const auto input = UNSAFE_BUFFERS(pdfium::span(vertices, count));
  std::vector<double> requested;
  requested.reserve(count * 2);
  for (const auto& vertex : input) {
    requested.push_back(vertex.x);
    requested.push_back(vertex.y);
  }
  const auto updated = BuildRevuStyledAppearance(*source, true, requested);
  return updated &&
         SaveRevuStyledAppearance(context->GetPage(), *annotation, *source, *updated, "Vertices", requested);
}

extern "C" FPDF_EXPORT FPDF_BOOL FPDF_CALLCONV
FPDFAnnot_SetLypdfStyledLineAppearance(FPDF_ANNOTATION handle,
                                      float width,
                                      int red,
                                      int green,
                                      int blue) {
  // Negative widths and the (-1, -1, -1) color retain the original values.
  // Retaining both fields is a read-only probe of the actual source appearance.
  auto* context = CPDFAnnotContextFromFPDFAnnotation(handle);
  const std::array<int, 3> rgb{red, green, blue};
  const bool retain_color = rgb == std::array<int, 3>{-1, -1, -1};
  if (!context || !std::isfinite(width) || (width >= 0 && !IsRevuPatternScale(width)) ||
      (!retain_color && !std::all_of(rgb.begin(), rgb.end(), [](int channel) {
        return channel >= 0 && channel <= 255;
      })) ||
      !FPDFAnnot_TranslateLypdfStyledLine(handle, 0, 0)) {
    return false;
  }

  auto annotation = context->GetMutableAnnotDict();
  auto source = ReadRevuStyledAppearance(*annotation);
  const bool polyline = annotation->GetNameFor("Subtype") == "PolyLine";
  const auto coordinates = annotation->GetArrayFor(polyline ? "Vertices" : "L");
  if (!source || !coordinates)
    return false;

  std::vector<double> points(coordinates->size());
  if (!ResolveRevuPatternScale(*annotation, *source, polyline, *coordinates, points))
    return false;

  const double next_width = width < 0 ? source->width : width;
  const auto next_color = retain_color
                              ? source->color
                              : std::array<double, 3>{red / 255., green / 255., blue / 255.};
  const bool change_width = next_width != source->width;
  const bool change_color = next_color != source->color;
  if (!change_width && !change_color)
    return true;

  RetainPtr<CPDF_Dictionary> border;
  RetainPtr<CPDF_Array> absolute_style;
  if (change_width) {
    // The original border dictionary can be shared with other annotations.
    border = ToDictionary(annotation->GetDictFor("BS")->Clone());
    if (!border || !ReadRevuPathCoordinates(*coordinates, 0, 0, points))
      return false;
    border->SetNewFor<CPDF_Number>("W", static_cast<float>(next_width));
    if (source->layout_scale == 1 && RailBooleanAt(*source->components, 0, true)) {
      // Revu interprets the leading flag as "Scale with Line Thickness".
      // Unit-scale motifs retain their current dimensions when this is off.
      absolute_style = ToArray(source->components->Clone());
      if (!absolute_style)
        return false;
      absolute_style->SetNewAt<CPDF_Boolean>(0, false);
    }
  }
  source->width = next_width;
  source->color = next_color;
  const auto updated = BuildRevuStyledAppearance(*source, polyline, points);
  if (!updated || !SaveRevuStyledAppearance(context->GetPage(), *annotation, *source,
                                            *updated, nullptr, points, !change_width)) {
    return false;
  }
  if (border)
    annotation->SetFor("BS", std::move(border));
  if (absolute_style)
    annotation->SetFor("LineStyle", std::move(absolute_style));
  if (change_color) {
    auto color = annotation->SetNewFor<CPDF_Array>("C");
    for (double channel : next_color)
      color->AppendNew<CPDF_Number>(static_cast<float>(channel));
  }
  return true;
}

extern "C" FPDF_EXPORT FPDF_BOOL FPDF_CALLCONV
FPDFAnnot_SetLypdfMarkupColors(FPDF_ANNOTATION handle,
                              FPDF_BYTESTRING operators,
                              uint32_t stroke,
                              uint32_t fill) {
  auto* annotation = CPDFAnnotContextFromFPDFAnnotation(handle);
  if (!pdfium::IsAuthed() || !annotation || !operators || !*operators ||
      (!stroke && !fill))
    return false;
  ByteString data(operators);
  if (data.GetLength() > 32768)
    return false;
  auto* doc = annotation->GetPage()->GetDocument();
  auto dictionary = annotation->GetMutableAnnotDict();
  auto original = dictionary->GetDictFor("AP");
  auto normal = original ? original->GetStreamFor("N") : nullptr;
  if (!doc || !normal || original->KeyExist("D") || original->KeyExist("R"))
    return false;
  // The appearance form can be shared. Replace only this annotation's copy.
  auto replacement = ToDictionary(original->Clone());
  auto stream = ToStream(normal->Clone());
  if (!replacement || !stream)
    return false;
  stream->SetDataAndRemoveFilter(data.unsigned_span());
  replacement->SetNewFor<CPDF_Reference>("N", doc, doc->AddIndirectObject(stream));
  auto write_color = [&](const char* name, uint32_t color) {
    auto values = dictionary->SetNewFor<CPDF_Array>(name);
    for (int bit : {16, 8, 0})
      values->AppendNew<CPDF_Number>(static_cast<float>((color >> bit) & 255) / 255.0f);
  };
  if (stroke)
    write_color("C", stroke);
  if (fill)
    write_color("IC", fill);
  dictionary->SetFor("AP", std::move(replacement));
  return true;
}
