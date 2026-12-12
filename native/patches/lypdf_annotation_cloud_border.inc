// Copyright 2026 The LYpdfium Authors. BSD-style license; see PDFium LICENSE.

extern "C" FPDF_EXPORT FPDF_BOOL FPDF_CALLCONV
FPDFAnnot_SetCloudyBorder(FPDF_ANNOTATION handle,
                          float intensity,
                          float stroke_width,
                          float rectangle_inset) {
  if (!pdfium::IsAuthed() || !std::isfinite(intensity) || intensity < 0 ||
      intensity > 2 || !std::isfinite(stroke_width) || stroke_width < 0 ||
      !std::isfinite(rectangle_inset) || rectangle_inset < 0) {
    return false;
  }
  auto* annotation = CPDFAnnotContextFromFPDFAnnotation(handle);
  if (!annotation)
    return false;
  auto dictionary = annotation->GetMutableAnnotDict();
  const auto subtype = dictionary->GetNameFor("Subtype");
  const bool has_inner_rectangle = subtype == "Square" || subtype == "Circle";
  if (!has_inner_rectangle && subtype != "Polygon")
    return false;

  auto effect = dictionary->GetOrCreateDictFor("BE");
  effect->SetNewFor<CPDF_Name>("S", "C");
  effect->SetNewFor<CPDF_Number>("I", intensity);
  auto border = dictionary->GetOrCreateDictFor("BS");
  border->SetNewFor<CPDF_Name>("S", "S");
  border->SetNewFor<CPDF_Number>("W", stroke_width);
  if (subtype == "Polygon")
    dictionary->SetNewFor<CPDF_Name>("IT", "PolygonCloud");

  if (has_inner_rectangle) {
    // All sides use the same inset. /Rect also encloses the appearance.
    auto inset = dictionary->SetNewFor<CPDF_Array>("RD");
    for (int i = 0; i < 4; ++i)
      inset->AppendNew<CPDF_Number>(rectangle_inset);
  }
  return true;
}

extern "C" FPDF_EXPORT FPDF_BOOL FPDF_CALLCONV
FPDFAnnot_GetCloudyBorderIntensity(FPDF_ANNOTATION handle, float* intensity) {
  auto* annotation = CPDFAnnotContextFromFPDFAnnotation(handle);
  if (!annotation || !intensity)
    return false;
  auto effect = annotation->GetAnnotDict()->GetDictFor("BE");
  if (!effect || effect->GetNameFor("S") != "C")
    return false;
  float value = effect->GetFloatFor("I");
  *intensity = std::isfinite(value) ? std::clamp(value, 0.0f, 2.0f) : 0.0f;
  return true;
}
