// Copyright 2026 The LYpdfium Authors. BSD-style license; see PDFium LICENSE.
#include "core/fpdfapi/page/cpdf_annotcontext.h"
#include "core/fpdfapi/page/ipdf_page.h"
#include <cstring>

namespace {

constexpr uint32_t kMaxAnnotationAsset = 64 * 1024 * 1024;
constexpr uint32_t kMaxPackedAnnotationAsset = kMaxAnnotationAsset + 128 * 1024;

const char* AnnotationAssetKey(int slot) {
  switch (slot) {
    case 1: return "Raster";
    case 2: return "Vector";
    default: return nullptr;
  }
}

bool IsPackedAnnotationAsset(const CPDF_Stream& stream, int slot) {
  const auto dict = stream.GetDict();
  const int bytes = dict->GetIntegerFor("PVBytes");
  return !stream.IsInline() && dict->GetNameFor("Type") == "LYPDFAnnotAsset" &&
         dict->GetIntegerFor("PVVersion") == 2 &&
         dict->GetIntegerFor("PVKind") == slot && bytes > 0 &&
         static_cast<uint32_t>(bytes) <= kMaxAnnotationAsset &&
         dict->GetNameFor("Filter") == "FlateDecode" &&
         !dict->KeyExist("DecodeParms") && stream.GetRawSize() > 0 &&
         stream.GetRawSize() <= kMaxPackedAnnotationAsset;
}

RetainPtr<const CPDF_Stream> GetPackedAnnotationAsset(FPDF_ANNOTATION handle,
                                                       int slot) {
  const char* key = AnnotationAssetKey(slot);
  auto* annot = CPDFAnnotContextFromFPDFAnnotation(handle);
  if (!key || !annot)
    return nullptr;
  auto assets = annot->GetAnnotDict()->GetDictFor("PV_Assets");
  auto stream = assets ? assets->GetStreamFor(key) : nullptr;
  return stream && IsPackedAnnotationAsset(*stream, slot) ? stream : nullptr;
}

}  // namespace

extern "C" FPDF_EXPORT FPDF_BOOL FPDF_CALLCONV
FPDFAnnot_GetPackedAssetInfo(FPDF_ANNOTATION handle,
                            int slot,
                            uint32_t* number,
                            uint32_t* original_bytes,
                            uint32_t* packed_bytes) {
  if (!pdfium::IsAuthed() || !number || !original_bytes || !packed_bytes)
    return false;
  auto stream = GetPackedAnnotationAsset(handle, slot);
  if (!stream)
    return false;
  *number = stream->GetObjNum();
  *original_bytes = stream->GetDict()->GetIntegerFor("PVBytes");
  *packed_bytes = static_cast<uint32_t>(stream->GetRawSize());
  return true;
}

extern "C" FPDF_EXPORT FPDF_BOOL FPDF_CALLCONV
FPDFAnnot_ReadPackedAsset(FPDF_ANNOTATION handle,
                          int slot,
                          uint8_t* output,
                          uint32_t bytes) {
  if (!pdfium::IsAuthed() || !output)
    return false;
  auto stream = GetPackedAnnotationAsset(handle, slot);
  if (!stream || stream->GetRawSize() != bytes)
    return false;
  auto access = pdfium::MakeRetain<CPDF_StreamAcc>(std::move(stream));
  access->LoadAllDataRaw();
  auto data = access->GetSpan();
  if (data.size() != bytes)
    return false;
  UNSAFE_BUFFERS(std::memcpy(output, data.data(), bytes));
  return true;
}

extern "C" FPDF_EXPORT uint32_t FPDF_CALLCONV
FPDFAnnot_WritePackedAsset(FPDF_ANNOTATION handle,
                           int slot,
                           uint32_t existing,
                           const uint8_t* data,
                           uint32_t bytes,
                           uint32_t original_bytes) {
  if (!pdfium::IsAuthed() || original_bytes == 0 ||
      original_bytes > kMaxAnnotationAsset)
    return 0;
  const char* key = AnnotationAssetKey(slot);
  auto* annot = CPDFAnnotContextFromFPDFAnnotation(handle);
  auto* doc = annot ? annot->GetPage()->GetDocument() : nullptr;
  if (!key || !doc)
    return 0;
  RetainPtr<CPDF_Stream> stream;
  if (existing) {
    stream = ToStream(doc->GetOrParseIndirectObject(existing));
    if (!stream || !IsPackedAnnotationAsset(*stream, slot) ||
        static_cast<uint32_t>(stream->GetDict()->GetIntegerFor("PVBytes")) != original_bytes)
      return 0;
  } else {
    if (!data || bytes == 0 || bytes > kMaxPackedAnnotationAsset)
      return 0;
    stream = doc->NewIndirect<CPDF_Stream>(
        UNSAFE_BUFFERS(pdfium::span(data, bytes)));
    auto dict = stream->GetMutableDict();
    dict->SetNewFor<CPDF_Name>("Type", "LYPDFAnnotAsset");
    dict->SetNewFor<CPDF_Name>("Filter", "FlateDecode");
    dict->SetNewFor<CPDF_Number>("PVVersion", 2);
    dict->SetNewFor<CPDF_Number>("PVKind", slot);
    dict->SetNewFor<CPDF_Number>("PVBytes", static_cast<int>(original_bytes));
  }
  auto assets = annot->GetMutableAnnotDict()->GetOrCreateDictFor("PV_Assets");
  assets->SetFor(key, stream->MakeReference(doc));
  return stream->GetObjNum();
}

extern "C" FPDF_EXPORT FPDF_BOOL FPDF_CALLCONV
FPDFAnnot_SetAssociatedPackedForm(FPDF_ANNOTATION handle, uint32_t number) {
  auto* annot = CPDFAnnotContextFromFPDFAnnotation(handle);
  auto* doc = annot ? annot->GetPage()->GetDocument() : nullptr;
  if (!pdfium::IsAuthed() || !doc || !number)
    return false;
  auto stream = ToStream(doc->GetOrParseIndirectObject(number));
  auto assets = annot->GetMutableAnnotDict()->GetMutableDictFor("PV_Assets");
  if (!assets || !stream || stream->GetDict()->GetNameFor("Subtype") != "Form")
    return false;
  assets->SetFor("AppearanceForm", stream->MakeReference(doc));
  return true;
}

extern "C" FPDF_EXPORT uint32_t FPDF_CALLCONV
FPDFAnnot_GetAssociatedPackedForm(FPDF_ANNOTATION handle) {
  auto* annot = CPDFAnnotContextFromFPDFAnnotation(handle);
  if (!pdfium::IsAuthed() || !annot)
    return 0;
  const auto* dictionary = annot->GetAnnotDict();
  auto assets = dictionary->GetDictFor("PV_Assets");
  auto form = assets ? assets->GetStreamFor("AppearanceForm") : nullptr;
  if (!form || form->IsInline() || form->GetDict()->GetNameFor("Subtype") != "Form")
    return 0;
  auto ap = dictionary->GetDictFor("AP");
  auto normal = ap ? ap->GetStreamFor("N") : nullptr;
  auto resources = normal ? normal->GetDict()->GetDictFor("Resources") : nullptr;
  auto forms = resources ? resources->GetDictFor("XObject") : nullptr;
  if (forms) {
    for (const auto& key : forms->GetKeys()) {
      if (forms->GetStreamFor(key.AsStringView()) == form)
        return form->GetObjNum();
    }
  }
  return 0;
}

extern "C" FPDF_EXPORT uint32_t FPDF_CALLCONV
FPDFXObject_GetAnnotationResourceNumber(FPDF_XOBJECT handle) {
  auto* context = XObjectContextFromFPDFXObject(handle);
  return pdfium::IsAuthed() && context && context->xobject
             ? context->xobject->GetObjNum() : 0;
}

extern "C" FPDF_EXPORT FPDF_XOBJECT FPDF_CALLCONV
FPDFXObject_OpenAnnotationResource(FPDF_DOCUMENT handle, uint32_t number) {
  auto* doc = CPDFDocumentFromFPDFDocument(handle);
  if (!pdfium::IsAuthed() || !doc || !number)
    return nullptr;
  auto stream = ToStream(doc->GetOrParseIndirectObject(number));
  if (!stream || stream->GetDict()->GetNameFor("Subtype") != "Form")
    return nullptr;
  auto context = std::make_unique<XObjectContext>();
  context->dest_doc = doc;
  context->xobject = std::move(stream);
  return FPDFXObjectFromXObjectContext(context.release());
}
