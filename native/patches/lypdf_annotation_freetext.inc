// Copyright 2026 The LYpdfium Authors. BSD-style license; see PDFium LICENSE.

#include <map>

#include "core/fpdfapi/parser/cpdf_number.h"
#include "core/fpdfapi/parser/cpdf_string.h"

extern "C" FPDF_EXPORT size_t FPDF_CALLCONV
FPDFAnnot_GetLypdfAnnotationNumbers(FPDF_ANNOTATION handle,
                                    FPDF_BYTESTRING dictionary_key,
                                    FPDF_BYTESTRING key,
                                    float* values,
                                    size_t capacity) {
  auto* annotation = CPDFAnnotContextFromFPDFAnnotation(handle);
  if (!annotation || !dictionary_key || !key || !values ||
      capacity < 1 || capacity > 16)
    return 0;
  auto* dictionary = annotation->GetAnnotDict();
  // Only the border dictionary is needed as a nested source.
  if (*dictionary_key && ByteStringView(dictionary_key) != "BS")
    return 0;
  auto border = *dictionary_key ? dictionary->GetDictFor(dictionary_key) : nullptr;
  if (*dictionary_key && !border)
    return 0;
  auto object = (border ? border.Get() : dictionary)->GetDirectObjectFor(key);
  if (!object)
    return 0;
  // SAFETY: caller supplies capacity writable floats, bounded above.
  auto output = UNSAFE_BUFFERS(pdfium::span(values, capacity));
  if (object->IsNumber()) {
    float value = object->GetNumber();
    if (!std::isfinite(value))
      return 0;
    output[0] = value;
    return 1;
  }
  const auto* array = object->AsArray();
  if (!array || array->size() > capacity)
    return 0;
  for (size_t index = 0; index < array->size(); ++index) {
    auto number = array->GetNumberAt(index);
    if (!number || !std::isfinite(number->GetNumber()))
      return 0;
    output[index] = number->GetNumber();
  }
  return array->size();
}

namespace {

int LypdfLineEndingCode(ByteStringView name) {
  constexpr std::array<ByteStringView, 10> endings = {
      "None", "Square", "Circle", "Diamond", "OpenArrow", "ClosedArrow",
      "Butt", "ROpenArrow", "RClosedArrow", "Slash"};
  auto found = std::ranges::find(endings, name);
  return found == endings.end() ? 10 : static_cast<int>(found - endings.begin());
}

}  // namespace

extern "C" FPDF_EXPORT size_t FPDF_CALLCONV
FPDFAnnot_GetLypdfAnnotationLineEndings(FPDF_ANNOTATION handle,
                                       int* values,
                                       size_t capacity) {
  auto* annotation = CPDFAnnotContextFromFPDFAnnotation(handle);
  if (!annotation || !values || capacity < 1 || capacity > 2)
    return 0;
  auto object = annotation->GetAnnotDict()->GetDirectObjectFor("LE");
  if (!object)
    return 0;
  // SAFETY: caller supplies capacity writable entries, bounded above.
  auto output = UNSAFE_BUFFERS(pdfium::span(values, capacity));
  if (object->IsName()) {
    output[0] = LypdfLineEndingCode(object->GetString().AsStringView());
    return 1;
  }
  const auto* array = object->AsArray();
  if (!array || array->size() > capacity)
    return 0;
  for (size_t index = 0; index < array->size(); ++index) {
    auto name = array->GetDirectObjectAt(index);
    if (!name || !name->IsName())
      return 0;
    output[index] = LypdfLineEndingCode(name->GetString().AsStringView());
  }
  return array->size();
}

extern "C" FPDF_EXPORT FPDF_BOOL FPDF_CALLCONV
FPDFAnnot_SetLypdfFreeTextLayout(FPDF_ANNOTATION handle,
                               const FS_RECTF* insets,
                               int alignment,
                               const FS_POINTF* line,
                               size_t point_count,
                               FPDF_BYTESTRING ending,
                               float ending_scale,
                               float rotation,
                               const FS_RECTF* form_box,
                               const FS_MATRIX* matrix) {
  auto* annotation = CPDFAnnotContextFromFPDFAnnotation(handle);
  if (!pdfium::IsAuthed() || !annotation || !insets || alignment < 0 ||
      alignment > 2 || !std::isfinite(rotation) ||
      (point_count != 0 && (!line || !ending ||
                           (point_count != 2 && point_count != 3))) ||
      (!!form_box != !!matrix))
    return false;
  auto dict = annotation->GetMutableAnnotDict();
  if (dict->GetNameFor("Subtype") != "FreeText")
    return false;
  const std::array<float, 4> values = {insets->left, insets->bottom,
                                      insets->right, insets->top};
  if (!std::all_of(values.begin(), values.end(),
                   [](float v) { return std::isfinite(v) && v >= 0; }))
    return false;
  if (matrix) {
    auto ap = dict->GetMutableDictFor("AP");
    auto stream = ap ? ap->GetMutableStreamFor("N") : nullptr;
    if (!stream)
      return false;
    auto form = stream->GetMutableDict();
    form->SetRectFor("BBox", {form_box->left, form_box->bottom,
                              form_box->right, form_box->top});
    form->SetMatrixFor("Matrix", {matrix->a, matrix->b, matrix->c, matrix->d,
                                  matrix->e, matrix->f});
  }
  dict->SetNewFor<CPDF_Number>("Q", alignment);
  if (rotation != 0)
    dict->SetNewFor<CPDF_Number>("Rotation", rotation);
  auto rd = dict->SetNewFor<CPDF_Array>("RD");
  for (float value : values)
    rd->AppendNew<CPDF_Number>(value);
  if (point_count) {
    dict->SetNewFor<CPDF_Name>("IT", "FreeTextCallout");
    dict->SetNewFor<CPDF_Name>("LE", ending);
    if (std::isfinite(ending_scale) && ending_scale > 0)
      dict->SetNewFor<CPDF_Number>("LES", ending_scale);
    auto cl = dict->SetNewFor<CPDF_Array>("CL");
    // SAFETY: caller provides point_count points.
    for (const auto& p : UNSAFE_BUFFERS(pdfium::span(line, point_count))) {
      if (!std::isfinite(p.x) || !std::isfinite(p.y))
        return false;
      cl->AppendNew<CPDF_Number>(p.x);
      cl->AppendNew<CPDF_Number>(p.y);
    }
  }
  return true;
}

extern "C" FPDF_EXPORT FPDF_BOOL FPDF_CALLCONV
FPDFAnnot_StageLypdfCloudPart(FPDF_ANNOTATION parent_handle,
                            FPDF_ANNOTATION part_handle) {
  auto* main = CPDFAnnotContextFromFPDFAnnotation(parent_handle);
  auto* part = CPDFAnnotContextFromFPDFAnnotation(part_handle);
  if (!pdfium::IsAuthed() || !main || !part ||
      main->GetPage() != part->GetPage())
    return false;
  auto* page = part->GetPage()->AsPDFPage();
  if (!page)
    return false;
  auto annots = page->GetMutableDict()->GetMutableArrayFor("Annots");
  auto owner = main->GetMutableAnnotDict();
  auto cloud = part->GetMutableAnnotDict();
  if (!annots || annots->size() < 2 || owner->IsInline() || cloud->IsInline() ||
      annots->GetDictAt(annots->size() - 1).Get() != cloud.Get() ||
      owner->GetNameFor("Subtype") != "FreeText" ||
      cloud->GetNameFor("Subtype") != "Polygon")
    return false;
  owner->SetNewFor<CPDF_Name>("ITEx", "PolyText");
  owner->SetNewFor<CPDF_Reference>("PV_CloudPart", page->GetDocument(), cloud->GetObjNum());
  owner->SetNewFor<CPDF_Boolean>("PV_CloudPending", true);
  cloud->SetNewFor<CPDF_Name>("IT", "PolygonCloud");
  cloud->SetNewFor<CPDF_Name>("ITEx", "PolyText");
  cloud->SetNewFor<CPDF_Boolean>("PV_CloudOwner", true);
  // A replacement is written at the final slot. Leave that slot for the
  // parent until the caller has committed all replacements and ordering.
  annots->RemoveAt(annots->size() - 1);
  return true;
}

// Materialize newly written pairs after the main annotation order is settled.
// Keep existing linked pairs together and remove companions of deleted or
// replaced LYPDF parents. A detached part from an external editor is retained.
extern "C" FPDF_EXPORT FPDF_BOOL FPDF_CALLCONV
FPDFPage_SyncLypdfCloudParts(FPDF_PAGE handle) {
  auto* page = CPDFPageFromFPDFPage(handle);
  if (!pdfium::IsAuthed() || !page)
    return false;
  auto annots = page->GetMutableDict()->GetMutableArrayFor("Annots");
  if (!annots || annots->size() == 0)
    return true;
  std::map<uint32_t, RetainPtr<CPDF_Dictionary>> entries;
  for (size_t i = 0; i < annots->size(); ++i) {
    auto entry = annots->GetMutableDictAt(i);
    if (entry && !entry->IsInline())
      entries.emplace(entry->GetObjNum(), entry);
  }
  auto* doc = page->GetDocument();
  std::vector<RetainPtr<CPDF_Object>> ordered;
  ordered.reserve(annots->size());
  for (size_t i = 0; i < annots->size(); ++i) {
    auto entry = annots->GetMutableDictAt(i);
    if (entry && entry->GetBooleanFor("PV_CloudOwner", false)) {
      auto owner = entry->GetDictFor("IRT");
      if (owner && entry->GetNameFor("RT") == "Group" &&
          (owner->GetDictFor("PV_CloudPart").Get() == entry.Get() ||
           owner->GetBooleanFor("PV_CloudPending", false) ||
           (entries.contains(owner->GetObjNum()) &&
            owner->GetNameFor("ITEx") != "PolyText")))
        continue;
    }
    if (entry) {
      auto cloud = entry->GetMutableDictFor("PV_CloudPart");
      bool pending = entry->GetBooleanFor("PV_CloudPending", false);
      if (pending && (!cloud || cloud->IsInline() || entry->IsInline()))
        return false;
      bool attached = cloud && entries.contains(cloud->GetObjNum()) &&
                      cloud->GetDictFor("IRT").Get() == entry.Get() &&
                      cloud->GetNameFor("RT") == "Group";
      if (cloud && (pending || attached)) {
        auto id = entry->GetUnicodeTextFor("NM").ToUTF8();
        auto cloud_id = id + "-cloud";
        if (pending || cloud->GetUnicodeTextFor("NM").ToUTF8() != cloud_id) {
          cloud->SetNewFor<CPDF_String>("NM", cloud_id);
          cloud->SetNewFor<CPDF_Reference>("IRT", doc, entry->GetObjNum());
          cloud->SetNewFor<CPDF_Name>("RT", "Group");
          auto group = entry->SetNewFor<CPDF_Array>("GroupNesting");
          group->AppendNew<CPDF_String>("Cloud+");
          group->AppendNew<CPDF_Name>(id);
          group->AppendNew<CPDF_Name>(cloud_id);
          if (auto layer = entry->GetObjectFor("OC"))
            cloud->SetFor("OC", layer->Clone());
          entry->RemoveFor("PV_CloudPending");
        }
        ordered.push_back(doc->New<CPDF_Reference>(doc, cloud->GetObjNum()));
      }
    }
    ordered.push_back(annots->GetMutableObjectAt(i));
  }
  annots->Clear();
  for (auto& entry : ordered)
    annots->Append(std::move(entry));
  return true;
}
