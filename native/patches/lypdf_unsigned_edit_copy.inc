// Included by fpdf_signature.cpp to share its signature inventory checks.

#include <functional>

namespace {

bool HasCertificateSignature(const CPDF_Dictionary* value) {
  if (!value) {
    return false;
  }
  auto range = value->GetArrayFor("ByteRange");
  return !value->GetByteStringFor("Contents").IsEmpty() ||
         (range && !range->IsEmpty());
}

class UnsignedEditCopy {
 public:
  UnsignedEditCopy();
  ~UnsignedEditCopy();

  bool InspectFields(RetainPtr<CPDF_Array> fields,
                     const ByteString& inherited_type,
                     RetainPtr<CPDF_Dictionary> inherited_value,
                     bool parent_removed) {
    for (size_t i = 0; i < fields->size(); ++i) {
      auto field = fields->GetMutableDictAt(i);
      // CollectSignatures has already validated the field tree, including cycles
      // and conflicting inherited attributes.
      if (!field) {
        return false;
      }
      ByteString type =
          field->KeyExist("FT") ? field->GetNameFor("FT") : inherited_type;
      auto value = field->KeyExist("V") ? field->GetMutableDictFor("V")
                                       : inherited_value;
      bool removed = type == "Sig" && HasCertificateSignature(value.Get());
      if (parent_removed && !removed) {
        return false;
      }
      if (removed) {
        removed_objects_.emplace(field.Get(), field);
        signature_values_.emplace(value.Get(), value);
        MarkEntry(fields, i);
      }
      if (expanded_fields_.insert(field.Get()).second) {
        if (auto kids = field->GetMutableArrayFor("Kids")) {
          if (!InspectFields(kids, type, value, removed)) {
            return false;
          }
        }
      }
    }
    return true;
  }

  bool InspectWidgets(CPDF_Document& document) {
    for (int page = 0; page < document.GetPageCount(); ++page) {
      auto dictionary = document.GetMutablePageDictionary(page);
      if (!dictionary) {
        return false;
      }
      auto annotations = dictionary->GetMutableArrayFor("Annots");
      if (!annotations) {
        continue;
      }
      for (size_t i = 0; i < annotations->size(); ++i) {
        auto annotation = annotations->GetMutableDictAt(i);
        if (!annotation || annotation->GetNameFor("Subtype") != "Widget") {
          continue;
        }
        RetainPtr<CPDF_Dictionary> value;
        if (removed_objects_.contains(annotation.Get()) ||
            IsSignedWidget(annotation, value)) {
          removed_objects_.emplace(annotation.Get(), annotation);
          if (value) {
            signature_values_.emplace(value.Get(), value);
          }
          MarkEntry(annotations, i);
        }
      }
    }
    return true;
  }

  void Apply(CPDF_Dictionary& root, CPDF_Dictionary& acro_form) {
    if (auto order = acro_form.GetMutableArrayFor("CO")) {
      for (size_t i = 0; i < order->size(); ++i) {
        if (removed_objects_.contains(order->GetDictAt(i).Get())) {
          MarkEntry(order, i);
        }
      }
    }
    for (auto& [identity, removal] : removals_) {
      for (size_t index : removal.indices) {
        removal.array->RemoveAt(index);
      }
    }
    // A full PDFium rewrite can retain unreachable indirect objects.
    for (auto& [identity, object] : removed_objects_) {
      for (const char* key : {"V", "AP", "AS"}) {
        object->RemoveFor(key);
      }
    }
    if (auto permissions = root.GetMutableDictFor("Perms")) {
      for (const char* key : {"DocMDP", "UR", "UR3"}) {
        if (auto signature = permissions->GetMutableDictFor(key)) {
          signature_values_.emplace(signature.Get(), signature);
        }
        permissions->RemoveFor(key);
      }
      if (permissions->IsEmpty()) {
        root.RemoveFor("Perms");
      }
    }
    for (auto& [identity, value] : signature_values_) {
      // The orphan may still be inspectable as a PDF object after saving.
      for (const char* key : {"Type", "Contents", "ByteRange", "Cert",
                              "Reference", "Filter", "SubFilter"}) {
        value->RemoveFor(key);
      }
    }
    acro_form.RemoveFor("SigFlags");
    root.RemoveFor("DSS");
  }

 private:
  struct ArrayRemoval {
    RetainPtr<CPDF_Array> array;
    std::set<size_t, std::greater<size_t>> indices;
  };

  void MarkEntry(const RetainPtr<CPDF_Array>& array, size_t index) {
    auto& item = removals_[array.Get()];
    item.array = array;
    item.indices.insert(index);
  }

  bool IsSignedWidget(const RetainPtr<CPDF_Dictionary>& annotation,
                      RetainPtr<CPDF_Dictionary>& signed_value) const {
    ByteString type;
    bool found_type = false;
    bool found_value = false;
    std::set<const CPDF_Dictionary*> ancestors;
    auto node = annotation;
    while (node && ancestors.size() < 128 && ancestors.insert(node.Get()).second) {
      if (!found_type && node->KeyExist("FT")) {
        found_type = true;
        type = node->GetNameFor("FT");
      }
      if (!found_value && node->KeyExist("V")) {
        found_value = true;
        signed_value = node->GetMutableDictFor("V");
      }
      if (found_type && found_value) {
        return type == "Sig" && HasCertificateSignature(signed_value.Get());
      }
      node = node->GetMutableDictFor("Parent");
    }
    return false;
  }

  std::map<const CPDF_Array*, ArrayRemoval> removals_;
  std::set<const CPDF_Dictionary*> expanded_fields_;
  std::map<const CPDF_Dictionary*, RetainPtr<CPDF_Dictionary>> removed_objects_;
  std::map<const CPDF_Dictionary*, RetainPtr<CPDF_Dictionary>> signature_values_;
};

UnsignedEditCopy::UnsignedEditCopy() = default;
UnsignedEditCopy::~UnsignedEditCopy() = default;

}  // namespace

extern "C" FPDF_EXPORT FPDF_BOOL FPDF_CALLCONV
FPDFDoc_RemoveSignaturesFromEditCopy(FPDF_DOCUMENT document) {
  auto* doc = CPDFDocumentFromFPDFDocument(document);
  if (!doc) {
    return false;
  }
  auto inventory = CollectSignatures(doc);
  auto root = doc->GetMutableRoot();
  if (!inventory || inventory->empty() || !root) {
    return false;
  }
  auto form = root->GetMutableDictFor("AcroForm");
  if (!form || form->KeyExist("XFA")) {
    return false;
  }
  auto fields = form->GetMutableArrayFor("Fields");
  UnsignedEditCopy copy;
  if (!fields || !copy.InspectFields(fields, ByteString(), nullptr, false) ||
      !copy.InspectWidgets(*doc)) {
    return false;
  }
  copy.Apply(*root, *form);
  auto remaining = CollectSignatures(doc);
  return remaining && remaining->empty();
}
