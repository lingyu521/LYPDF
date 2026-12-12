// Copyright 2026 The LYpdfium Authors. BSD-style license; see PDFium LICENSE.

extern "C" FPDF_EXPORT FPDF_BOOL FPDF_CALLCONV
FPDFAnnot_SetLypdfCircleArc(FPDF_ANNOTATION handle,
                            float start,
                            float end,
                            float rotation,
                            float inset) {
  auto* annotation = CPDFAnnotContextFromFPDFAnnotation(handle);
  if (!pdfium::IsAuthed() || !annotation || !std::isfinite(start) ||
      !std::isfinite(end) || !std::isfinite(rotation) ||
      !std::isfinite(inset) || inset < 0)
    return false;
  auto dict = annotation->GetMutableAnnotDict();
  if (dict->GetNameFor("Subtype") != "Circle")
    return false;
  dict->SetNewFor<CPDF_Name>("IT", "CircleArc");
  dict->SetNewFor<CPDF_Number>("Angle1", start);
  dict->SetNewFor<CPDF_Number>("Angle2", end);
  if (rotation)
    dict->SetNewFor<CPDF_Number>("Rotation", rotation);
  auto rd = dict->SetNewFor<CPDF_Array>("RD");
  for (size_t index = 0; index < 4; ++index)
    rd->AppendNew<CPDF_Number>(inset);
  return true;
}

extern "C" FPDF_EXPORT FPDF_BOOL FPDF_CALLCONV
FPDFAnnot_GetLypdfCircleArcFormBox(FPDF_ANNOTATION handle, FS_RECTF* box) {
  auto* annotation = CPDFAnnotContextFromFPDFAnnotation(handle);
  if (!annotation || !box)
    return false;
  const auto* dict = annotation->GetAnnotDict();
  if (dict->GetNameFor("IT") != "CircleArc")
    return false;
  auto ap = dict->GetDictFor("AP");
  auto stream = ap ? ap->GetStreamFor("N") : nullptr;
  if (!stream)
    return false;
  auto form = stream->GetDict();
  auto coordinates = form->GetArrayFor("BBox");
  if (!coordinates || coordinates->size() != 4)
    return false;
  auto bounds = form->GetRectFor("BBox");
  if (!std::isfinite(bounds.left) || !std::isfinite(bounds.right) ||
      !std::isfinite(bounds.top) || !std::isfinite(bounds.bottom) ||
      bounds.left >= bounds.right || bounds.bottom >= bounds.top)
    return false;
  box->left = bounds.left;
  box->right = bounds.right;
  box->top = bounds.top;
  box->bottom = bounds.bottom;
  return true;
}

extern "C" FPDF_EXPORT FPDF_BOOL FPDF_CALLCONV
FPDFAnnot_SetLypdfCircleArcForm(FPDF_ANNOTATION handle,
                               const FS_RECTF* box,
                               const FS_MATRIX* matrix) {
  auto* annotation = CPDFAnnotContextFromFPDFAnnotation(handle);
  if (!pdfium::IsAuthed() || !annotation || !box || !matrix)
    return false;
  const std::array<float, 10> values = {
      box->left, box->bottom, box->right, box->top, matrix->a,
      matrix->b, matrix->c, matrix->d, matrix->e, matrix->f};
  if (!std::ranges::all_of(values, [](float value) {
        return std::isfinite(value) && std::abs(value) <= 1E8f;
      }) ||
      box->left >= box->right || box->bottom >= box->top)
    return false;
  auto dict = annotation->GetMutableAnnotDict();
  if (dict->GetNameFor("IT") != "CircleArc")
    return false;
  auto ap = dict->GetMutableDictFor("AP");
  auto stream = ap ? ap->GetMutableStreamFor("N") : nullptr;
  if (!stream)
    return false;
  auto form = stream->GetMutableDict();
  form->SetRectFor("BBox", {box->left, box->bottom, box->right, box->top});
  form->SetMatrixFor(
      "Matrix", {matrix->a, matrix->b, matrix->c, matrix->d, matrix->e,
                 matrix->f});
  return true;
}

namespace {

constexpr size_t kCurveHandleFields = 5;
constexpr size_t kMaxCurveHandleValues = 8192 * kCurveHandleFields;

bool LypdfSupportsCurveHandles(const CPDF_Dictionary& dict) {
  auto subtype = dict.GetNameFor("Subtype");
  return subtype == "PolyLine" || subtype == "Polygon";
}

bool LypdfIsFiniteCurveHandleValue(size_t field, float value) {
  if (!std::isfinite(value) || std::abs(value) > 1E8f)
    return false;
  return field % kCurveHandleFields != 0 ||
         (value >= 0 && value < kMaxCurveHandleValues / kCurveHandleFields &&
          value == std::floor(value));
}

}  // namespace

extern "C" FPDF_EXPORT size_t FPDF_CALLCONV
FPDFAnnot_GetLypdfCurveHandles(FPDF_ANNOTATION handle,
                                float* values,
                                size_t capacity) {
  auto* annotation = CPDFAnnotContextFromFPDFAnnotation(handle);
  if (!annotation)
    return 0;
  const auto* dictionary = annotation->GetAnnotDict();
  if (!LypdfSupportsCurveHandles(*dictionary))
    return 0;
  auto array = dictionary->GetArrayFor("Curves");
  if (!array || array->size() > kMaxCurveHandleValues ||
      array->size() % kCurveHandleFields)
    return 0;
  if (!values)
    return capacity == 0 ? array->size() : 0;
  if (capacity < array->size() || capacity > kMaxCurveHandleValues)
    return 0;
  // SAFETY: the caller provides capacity floats, bounded above.
  auto output = UNSAFE_BUFFERS(pdfium::span(values, capacity));
  for (size_t field = 0; field < array->size(); ++field) {
    auto number = array->GetNumberAt(field);
    if (!number || !LypdfIsFiniteCurveHandleValue(field, number->GetNumber()))
      return 0;
    output[field] = number->GetNumber();
  }
  return array->size();
}

extern "C" FPDF_EXPORT FPDF_BOOL FPDF_CALLCONV
FPDFAnnot_SetLypdfCurveHandles(FPDF_ANNOTATION handle,
                                const float* values,
                                size_t count) {
  auto* annotation = CPDFAnnotContextFromFPDFAnnotation(handle);
  if (!pdfium::IsAuthed() || !annotation || !values || !count ||
      count > kMaxCurveHandleValues || count % kCurveHandleFields)
    return false;
  auto dictionary = annotation->GetMutableAnnotDict();
  if (!LypdfSupportsCurveHandles(*dictionary))
    return false;
  auto vertices = dictionary->GetArrayFor("Vertices");
  if (!vertices || vertices->size() % 2)
    return false;
  // SAFETY: caller provides count floats, bounded above.
  auto input = UNSAFE_BUFFERS(pdfium::span(values, count));
  for (size_t field = 0; field < count; ++field) {
    if (!LypdfIsFiniteCurveHandleValue(field, input[field]) ||
        (field % kCurveHandleFields == 0 &&
         input[field] >= vertices->size() / 2))
      return false;
  }
  auto array = dictionary->SetNewFor<CPDF_Array>("Curves");
  for (float value : input)
    array->AppendNew<CPDF_Number>(value);
  return true;
}
