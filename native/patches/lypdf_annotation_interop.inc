// Copyright 2026 The LYpdfium Authors. BSD-style license; see PDFium LICENSE.

#include <algorithm>
#include <array>
#include <charconv>
#include <cmath>

#include "core/fdrm/fx_crypt_sha.h"
#include "core/fpdfapi/parser/cpdf_stream_acc.h"
#include "core/fpdfapi/parser/fpdf_parser_decode.h"
#include "core/fpdfdoc/cpdf_color_utils.h"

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
