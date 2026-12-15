// Copyright 2026 The LYpdfium Authors. BSD-style license; see PDFium LICENSE.

// Replace only the writer-owned entries of the selected annotation. Keep its
// identity, its /Annots slot and other keys such as /OC, /Popup and /P.
extern "C" FPDF_EXPORT FPDF_BOOL FPDF_CALLCONV
FPDFAnnot_CommitReplacement(FPDF_PAGE handle, int index) {
  if (!pdfium::IsAuthed() || index < 0)
    return false;
  auto* page = CPDFPageFromFPDFPage(handle);
  if (!page)
    return false;
  auto annots = page->GetMutableDict()->GetMutableArrayFor("Annots");
  if (!annots || annots->size() < 2 ||
      static_cast<size_t>(index) >= annots->size() - 1)
    return false;
  auto original = annots->GetMutableDictAt(index);
  auto replacement = annots->GetMutableDictAt(annots->size() - 1);
  if (!original || !replacement || original == replacement)
    return false;
  const auto id = replacement->GetUnicodeTextFor("NM");
  if (id.IsEmpty() || id != original->GetUnicodeTextFor("NM"))
    return false;

  constexpr const char* kOptionalWriterKeys[] = {
      "AP", "AS", "BE", "Border", "BS", "C", "CA", "ca", "CL", "Contents", "DA", "DS",
      "IC", "InkList", "IT", "L", "LE", "LES", "LL", "LLE", "Measure", "QuadPoints",
      "Q", "RC", "RD", "Rotation", "Subj", "T", "Vertices",
      "PV_CloudPart", "PV_CloudPending", "PV_Ext", "PV_Spec", "PV_SpecV2",
      "PV_Assets", "PV_ParentId", "PV_APDigest", "Pattern", "PatternName",
      "PatternColor", "PatternScale", "FillOpacity"};
  if (original->KeyExist("PatternName") || replacement->KeyExist("PatternName"))
    original->RemoveFor("BM");
  if (original->KeyExist("PV_CloudPart")) {
    original->RemoveFor("ITEx");
    original->RemoveFor("GroupNesting");
  }
  if (original->GetUnicodeTextFor("PV_ParentId") !=
      replacement->GetUnicodeTextFor("PV_ParentId")) {
    original->RemoveFor("IRT");
    original->RemoveFor("RT");
  }
  for (const char* key : kOptionalWriterKeys)
    original->RemoveFor(key);
  for (const auto& key : replacement->GetKeys())
    original->SetFor(key, replacement->RemoveFor(key.AsStringView()));
  const uint32_t scratch_number = replacement->GetObjNum();
  annots->RemoveAt(annots->size() - 1);
  if (!replacement->IsInline())
    page->GetDocument()->DeleteIndirectObject(scratch_number);
  return true;
}

// Reposition existing array references without regenerating any annotations.
extern "C" FPDF_EXPORT FPDF_BOOL FPDF_CALLCONV
FPDFPage_SetAnnotationOrder(FPDF_PAGE handle, const int* order, size_t count) {
  if (!pdfium::IsAuthed() || !order || count > 100000)
    return false;
  auto* page = CPDFPageFromFPDFPage(handle);
  if (!page)
    return false;
  auto annots = page->GetMutableDict()->GetMutableArrayFor("Annots");
  if (!annots || annots->size() != count)
    return false;
  std::vector<bool> seen(count);
  std::vector<RetainPtr<CPDF_Object>> entries;
  entries.reserve(count);
  for (size_t i = 0; i < count; ++i) {
    const int index = order[i];
    if (index < 0 || static_cast<size_t>(index) >= count || seen[index])
      return false;
    seen[index] = true;
    entries.push_back(annots->GetMutableObjectAt(index));
  }
  for (size_t i = 0; i < count; ++i)
    annots->SetAt(i, std::move(entries[i]));
  return true;
}

// Flat Revu-compatible groups for LYPDF drafting symbols. The caller supplies
// page slots in symbol order after all replacements and reordering. Never bind
// a conventional reply, an external annotation or another group's child.
extern "C" FPDF_EXPORT FPDF_BOOL FPDF_CALLCONV
FPDFPage_SetLypdfDraftGroup(FPDF_PAGE handle, const int* slots, size_t count) {
  if (!pdfium::IsAuthed() || !slots || count < 2 || count > 32)
    return false;
  auto* page = CPDFPageFromFPDFPage(handle);
  if (!page)
    return false;
  auto annots = page->GetMutableDict()->GetMutableArrayFor("Annots");
  if (!annots || count > annots->size())
    return false;
  std::vector<RetainPtr<CPDF_Dictionary>> members;
  std::vector<ByteString> ids;
  std::set<ByteString> seen;
  // SAFETY: the managed interop call pins exactly count page indices.
  const auto indices = UNSAFE_BUFFERS(pdfium::span(slots, count));
  for (int slot : indices) {
    if (slot < 0 || static_cast<size_t>(slot) >= annots->size())
      return false;
    auto entry = annots->GetMutableDictAt(slot);
    if (!entry || entry->IsInline() || entry->KeyExist("PV_ParentId") ||
        entry->KeyExist("PV_CloudPart") ||
        (!entry->KeyExist("PV_Spec") && !entry->KeyExist("PV_SpecV2")))
      return false;
    if (entry->KeyExist("IRT") || entry->KeyExist("RT")) {
      if (members.empty() || entry->GetNameFor("RT") != "Group" ||
          entry->GetDictFor("IRT").Get() != members.front().Get())
        return false;
    }
    if (!members.empty() && entry->KeyExist("GroupNesting"))
      return false;
    auto id = entry->GetUnicodeTextFor("NM").ToUTF8();
    if (id.IsEmpty() || id.GetLength() > 127 || !seen.insert(id).second)
      return false;
    ids.push_back(id);
    members.push_back(entry);
  }
  auto* doc = page->GetDocument();
  auto nesting = members.front()->SetNewFor<CPDF_Array>("GroupNesting");
  nesting->AppendNew<CPDF_String>("Group");
  for (size_t i = 0; i < members.size(); ++i) {
    nesting->AppendNew<CPDF_Name>(ids[i]);
    if (i == 0)
      continue;
    members[i]->SetNewFor<CPDF_Reference>("IRT", doc, members.front()->GetObjNum());
    members[i]->SetNewFor<CPDF_Name>("RT", "Group");
  }
  return true;
}
