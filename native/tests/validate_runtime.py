"""Exercise the actual PDFium DLL in a fresh process, without user documents."""
from __future__ import annotations

import argparse
import ctypes as c
import hashlib
import json
import os
from pathlib import Path
import random
import re
import struct
import sys
import zlib

import pymupdf as fitz


def sha256(path: Path) -> str:
    return hashlib.sha256(path.read_bytes()).hexdigest()


def exports(path: Path) -> set[str]:
    data = path.read_bytes()
    pe = struct.unpack_from('<I', data, 60)[0]
    sections = struct.unpack_from('<H', data, pe + 6)[0]
    optional_size = struct.unpack_from('<H', data, pe + 20)[0]
    optional = pe + 24
    directory = optional + (112 if struct.unpack_from('<H', data, optional)[0] == 0x20b else 96)

    def offset(rva: int) -> int:
        for index in range(sections):
            section = optional + optional_size + index * 40
            virtual_size, virtual, raw_size, raw = struct.unpack_from('<IIII', data, section + 8)
            if virtual <= rva < virtual + max(virtual_size, raw_size):
                return raw + rva - virtual
        raise ValueError(f'Unmapped PE address: {rva}')

    table = offset(struct.unpack_from('<I', data, directory)[0])
    count = struct.unpack_from('<I', data, table + 24)[0]
    names = offset(struct.unpack_from('<I', data, table + 32)[0])
    result = set()
    for index in range(count):
        start = offset(struct.unpack_from('<I', data, names + 4 * index)[0])
        result.add(data[start:data.index(b'\0', start)].decode('ascii'))
    return result


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument('--runtime', type=Path, required=True)
    parser.add_argument('--baseline', type=Path, required=True)
    parser.add_argument('--output', type=Path, required=True)
    parser.add_argument('--expect-upgrade', action='store_true')
    parser.add_argument('--expect-large-raw-images', action='store_true',
                        help='Verify lossless image encoding decisions on a full save')
    parser.add_argument('--expect-page-signatures', action='store_true',
                        help='Verify page-only, inherited, registered and empty signature fields')
    parser.add_argument('--source-directory', type=Path,
                        help='Extracted LYpdfium source with guard and upstream fixtures')
    parser.add_argument('--expect-maintenance', help='Require this LYpdfium maintenance series')
    parser.add_argument('--baseline-report', type=Path)
    parser.add_argument('--sample', type=Path, action='append', default=[])
    args = parser.parse_args()
    if args.expect_maintenance:
        args.expect_upgrade = True
    runtime = args.runtime.resolve()
    output = args.output.resolve()
    output.mkdir(parents=True, exist_ok=True)
    native = Path(__file__).resolve().parents[1]
    source_root = args.source_directory or native / 'LYpdfium'
    project = native.parent
    dll_path = runtime / 'LYpdfium.dll'
    if not dll_path.exists():
        dll_path = runtime / 'pdfium.dll'
    report = {'runtime': str(runtime), 'dll_sha256': sha256(dll_path),
              'baseline_sha256': sha256(args.baseline), 'checks': [], 'observations': {}}

    def check(name: str, condition: bool, **details):
        report['checks'].append({'name': name, 'passed': bool(condition), **details})
        if not condition:
            raise AssertionError(f'{name}: {details}')

    try:
        if args.baseline_report:
            previous = json.loads(args.baseline_report.read_text(encoding='utf-8'))
            check('baseline_report_matches_dll', previous.get('passed') is True and
                  previous.get('dll_sha256') == report['baseline_sha256'])
        previous_exports = exports(args.baseline)
        current_exports = exports(dll_path)
        check('preserve_all_baseline_exports', previous_exports <= current_exports,
              baseline_count=len(previous_exports), current_count=len(current_exports),
              missing=sorted(previous_exports - current_exports))
        imports = set()
        for source in (project / 'src').rglob('*.cs'):
            text = source.read_text(encoding='utf-8-sig')
            for match in re.finditer(
                r'\[DllImport\("pdfium"(?P<options>.*?)\)\]\s*'
                r'(?:public|private|internal)\s+static\s+extern\s+\S+\s+(?P<name>\w+)',
                text, re.S):
                entry = re.search(r'EntryPoint\s*=\s*"([^"]+)"', match['options'])
                imports.add(entry[1] if entry else match['name'])
        required_imports = imports if args.expect_upgrade else {
            name for name in imports if not name.startswith('LYpdfium_')}
        check('managed_pdfium_imports_resolve', required_imports <= current_exports,
              imports=len(required_imports), missing=sorted(required_imports - current_exports))

        if (runtime / 'skia.dll').is_file():
            report['skia_sha256'] = sha256(runtime / 'skia.dll')
        dll_directory = os.add_dll_directory(str(runtime))
        dll = c.WinDLL(str(dll_path))
        pointer = c.c_void_p
        integer = c.c_int
        ulong = c.c_ulong

        def bind(name, result, *parameters):
            function = getattr(dll, name)
            function.restype = result
            function.argtypes = list(parameters)
            return function

        if args.expect_upgrade:
            version = bind('LYpdfium_GetVersion', c.c_char_p)
            upstream = bind('LYpdfium_GetUpstreamRevision', c.c_char_p)
            build_info = bind('LYpdfium_GetBuildInfo', c.c_char_p)
            check('independent_engine_version', version() == b'1.0.0')
            check('recorded_upstream_revision',
                  upstream() == b'1348385bb7c8dbc0d667d4b00f038a1d4684a196')
            report['engine'] = build_info().decode()
            if args.expect_maintenance:
                check('maintenance_series', report['engine'].endswith(f'; maintenance={args.expect_maintenance})'),
                      actual=report['engine'])

        init = bind('FPDF_InitLibrary', None)
        destroy = bind('FPDF_DestroyLibrary', None)
        guard = bind('LYPDF_GuardInit', integer, pointer, integer)
        create = bind('FPDF_CreateNewDocument', pointer)
        load = bind('FPDF_LoadDocument', pointer, c.c_char_p, c.c_char_p)
        close = bind('FPDF_CloseDocument', None, pointer)
        new_page = bind('FPDFPage_New', pointer, pointer, integer, c.c_double, c.c_double)
        load_page = bind('FPDF_LoadPage', pointer, pointer, integer)
        close_page = bind('FPDF_ClosePage', None, pointer)
        count_objects = bind('FPDFPage_CountObjects', integer, pointer)
        rectangle = bind('FPDFPageObj_CreateNewRect', pointer, *([c.c_float] * 4))
        fill = bind('FPDFPageObj_SetFillColor', integer, pointer, *([c.c_uint] * 4))
        draw_mode = bind('FPDFPath_SetDrawMode', integer, pointer, integer, integer)
        insert = bind('FPDFPage_InsertObject', None, pointer, pointer)
        generate = bind('FPDFPage_GenerateContent', integer, pointer)
        bitmap_create = bind('FPDFBitmap_CreateEx', pointer, integer, integer, integer, pointer, integer)
        bitmap_fill = bind('FPDFBitmap_FillRect', integer, pointer, integer, integer, integer, integer, c.c_uint)
        bitmap_buffer = bind('FPDFBitmap_GetBuffer', pointer, pointer)
        bitmap_stride = bind('FPDFBitmap_GetStride', integer, pointer)
        bitmap_destroy = bind('FPDFBitmap_Destroy', None, pointer)
        render = bind('FPDF_RenderPageBitmap', None, pointer, pointer, *([integer] * 6))
        write_callback = c.CFUNCTYPE(integer, pointer, pointer, ulong)

        class Writer(c.Structure):
            _fields_ = [('version', integer), ('WriteBlock', write_callback)]

        save_copy = bind('FPDF_SaveAsCopy', integer, pointer, c.POINTER(Writer), ulong)

        def save(document, path):
            blocks = []

            @write_callback
            def write(_writer, buffer, size):
                blocks.append(c.string_at(buffer, size))
                return 1

            writer = Writer(1, write)
            check('native_save_' + path.stem, save_copy(document, c.byref(writer), 0) == 1)
            path.write_bytes(b''.join(blocks))

        def pixels(page, width=200, height=200, rotation=0):
            bitmap = bitmap_create(width, height, 4, None, 0)
            check('create_render_bitmap', bool(bitmap))
            bitmap_fill(bitmap, 0, 0, width, height, 0xffffffff)
            render(bitmap, page, 0, 0, width, height, rotation, 1)
            data = c.string_at(bitmap_buffer(bitmap), bitmap_stride(bitmap) * height)
            bitmap_destroy(bitmap)
            return data

        def open_pdf(path, password=None):
            document = load(str(path).encode('utf-8'), password)
            check('load_' + path.stem, bool(document))
            page = load_page(document, 0)
            check('load_page_' + path.stem, bool(page))
            return document, page

        init()
        token_source = (source_root / 'fpdfsdk/fpdf_lyguard.cpp').read_text(encoding='utf-8-sig')
        token_body = re.search(r'kGuardToken\[\]\s*=\s*\{(.*?)\}', token_source, re.S)[1]
        token = bytes(int(value, 16) for value in re.findall(r'0x([0-9a-fA-F]{2})', token_body))
        token_buffer = c.create_string_buffer(token)
        check('custom_engine_handshake', guard(token_buffer, len(token)) == 1)

        if args.expect_page_signatures:
            sig_count = bind('FPDF_GetSignatureCount', integer, pointer)
            sig_at = bind('FPDF_GetSignatureObject', pointer, pointer, integer)
            permission = bind('FPDFSignatureObj_GetDocMDPPermission', c.c_uint, pointer)

            # Synthetic field structure only. These bytes are not a signed payload.
            for case, expected in [('page-widgets', [1, 2]), ('mixed-fields', [2, 1]),
                                   ('unsigned-fields', []), ('cyclic-parent', None)]:
                path = output / (case + '.pdf')
                with fitz.open() as sample:
                    sheet = sample.new_page(width=400, height=180)

                    def obj(definition):
                        xref = sample.get_new_xref()
                        sample.update_object(xref, '<< ' + definition + ' >>')
                        return f'{xref} 0 R'

                    def value(level, data='/Contents <010203> /ByteRange [0 1 3 1]'):
                        return obj(f'/Type /Sig {data} /Reference [<< /Type /SigRef '
                                   f'/TransformMethod /DocMDP /TransformParams << '
                                   f'/Type /TransformParams /P {level} >> >>]')

                    ap = obj('/Type /XObject /Subtype /Form /BBox [0 0 50 50] /Resources <<>>')
                    sample.update_stream(int(ap.split()[0]), b'1 0 0 rg 5 5 40 40 re f')
                    annotations = []

                    def widget(x, attrs, flags=4):
                        field = obj(f'/Type /Annot /Subtype /Widget /Rect [{x} 10 {x+50} 60] '
                                    f'/AP << /N {ap} >> /F {flags} {attrs}')
                        annotations.append(field)
                        return field

                    if case == 'unsigned-fields':
                        widget(10, '/FT /Sig /T (Empty)')
                        widget(80, '/FT /Sig /T (ReferenceOnly) /V ' + value(1, ''))
                        widget(150, '/FT /Tx /T (Text) /V (Regular text)')
                        annotations.append(obj('/Subtype /Stamp /Rect [220 10 270 60] '
                                               f'/AP << /N {ap} >> /V {value(1)}'))
                    elif case == 'cyclic-parent':
                        parent = obj('/T (Cycle)')
                        sample.xref_set_key(int(parent.split()[0]), 'Parent', parent)
                        widget(10, f'/Parent {parent}')
                    else:
                        shared = value(1)
                        widget(10, f'/FT /Sig /T (Visible) /V {shared}')
                        widget(80, f'/FT /Sig /T (Repeated) /V {shared}')
                        parent = obj(f'/FT /Sig /T (Inherited) /V {value(2)}')
                        child = widget(150, f'/Parent {parent}')
                        sample.xref_set_key(int(parent.split()[0]), 'Kids', f'[{child}]')
                        widget(220, f'/FT /Sig /T (Hidden) /V {shared}', flags=6)
                        widget(290, f'/FT /Sig /T (NoView) /V {shared}', flags=36)
                        if case == 'mixed-fields':
                            sample.xref_set_key(sample.pdf_catalog(), 'AcroForm',
                                                f'<< /Fields [{parent}] >>')
                    sample.xref_set_key(sheet.xref, 'Annots', '[' + ' '.join(annotations) + ']')
                    sample.save(path)
                signed = load(str(path).encode('utf-8'), None)
                check(case + '_load', signed)
                try:
                    count = sig_count(signed)
                    check(case + '_count', count == (-1 if expected is None else len(expected)),
                          actual=count)
                    if expected is not None:
                        levels = [permission(sig_at(signed, i)) for i in range(count)]
                        check(case + '_permissions', levels == expected, actual=levels)
                        check(case + '_end', not sig_at(signed, count))
                finally:
                    close(signed)

        document = create()
        page = new_page(document, 0, 200, 200)
        shape = rectangle(20, 20, 120, 120)
        check('create_vector_path', bool(shape))
        check('set_vector_color', fill(shape, 210, 30, 50, 255) == 1)
        check('set_vector_fill', draw_mode(shape, 2, 0) == 1)
        insert(page, shape)
        check('generate_vector_content', generate(page) == 1)
        original_pixels = pixels(page)
        check('vector_is_visible', original_pixels != b'\xff' * len(original_pixels))

        class Rect(c.Structure):
            _fields_ = [('left', c.c_float), ('top', c.c_float),
                        ('right', c.c_float), ('bottom', c.c_float)]

        create_annot = bind('FPDFPage_CreateAnnot', pointer, pointer, integer)
        annot_rect = bind('FPDFAnnot_SetRect', integer, pointer, c.POINTER(Rect))
        close_annot = bind('FPDFPage_CloseAnnot', None, pointer)
        for subtype in (1, 5, 9):
            annot = create_annot(page, subtype)
            check('create_annotation_' + str(subtype), bool(annot))
            check('annotation_rectangle_' + str(subtype),
                  annot_rect(annot, c.byref(Rect(150, 180, 190, 150))) == 1)
            close_annot(annot)
        annotated = output / 'annotations.pdf'
        save(document, annotated)
        with fitz.open(annotated) as independent:
            entry_type, entries = independent.xref_get_key(independent[0].xref, 'Annots')
            check('saved_annotations_are_indirect_references',
                  entry_type == 'array' and '<<' not in entries
                  and len(re.findall(r'\d+\s+0\s+R', entries)) == 3,
                  annots=entries)

        assign = bind('FPDFLayer_AssignMarks', integer, pointer, pointer, integer)
        layer_count = bind('FPDFLayer_GetCount', integer, pointer)
        check('assign_standard_mark_layer', assign(document, page, 0) == 1)
        check('mark_layer_exists', layer_count(document) == 1)

        class Point(c.Structure):
            _fields_ = [('x', c.c_float), ('y', c.c_float)]

        region = (Point * 4)(Point(30, 30), Point(60, 30), Point(60, 60), Point(30, 60))
        snapshot = bind('FPDFPage_SnapshotObjects', pointer, pointer, c.POINTER(Point), integer, c.c_float, c.c_float)
        snapshot_object = snapshot(page, region, 4, 100.0, 100.0)
        check('custom_vector_snapshot', bool(snapshot_object))
        insert(page, snapshot_object)
        erase = bind('FPDFPage_EraseContent', integer, pointer, c.POINTER(Point), integer)
        check('custom_vector_erase', erase(page, region, 4) > 0)
        check('regenerate_custom_edits', generate(page) == 1)
        edited_pixels = pixels(page)
        edited = output / 'custom-edits.pdf'
        save(document, edited)
        close_page(page)
        close(document)
        document, page = open_pdf(edited)
        check('custom_edits_survive_save_and_reload', pixels(page) == edited_pixels)
        check('standard_layer_survives_save_and_reload', layer_count(document) == 1)
        report['observations']['custom_edit_pixels_sha256'] = hashlib.sha256(edited_pixels).hexdigest()
        if args.baseline_report:
            check('custom_edit_pixels_match_preserved_runtime',
                  report['observations']['custom_edit_pixels_sha256'] ==
                  previous['observations']['custom_edit_pixels_sha256'])
        close_page(page)
        close(document)
        with fitz.open(edited) as independent:
            check('independent_reader_opens_custom_edits', independent.page_count == 1)
            check('independent_reader_retains_standard_ocg', bool(independent.get_ocgs()))
            check('independent_reader_renders_custom_edits', len(independent[0].get_pixmap().samples) > 0)

        version2 = output / 'version2-input.pdf'
        version2.write_bytes(annotated.read_bytes().replace(b'%PDF-1.7', b'%PDF-2.0', 1))
        document, page = open_pdf(version2)
        saved2 = output / 'version2-saved.pdf'
        save(document, saved2)
        version_preserved = saved2.read_bytes().startswith(b'%PDF-2.0')
        report['observations']['pdf2_header_preserved'] = version_preserved
        if args.expect_upgrade:
            check('pdf2_major_version_preserved', version_preserved)
        close_page(page)
        close(document)

        pause_callback = c.CFUNCTYPE(integer, pointer)

        class Pause(c.Structure):
            _fields_ = [('version', integer), ('NeedToPauseNow', pause_callback), ('user', pointer)]

        @pause_callback
        def pause_now(_pause):
            return 1

        start = bind('FPDF_RenderPageBitmap_Start', integer, pointer, pointer,
                     *([integer] * 6), c.POINTER(Pause))
        continue_render = bind('FPDF_RenderPage_Continue', integer, pointer, c.POINTER(Pause))
        finish_render = bind('FPDF_RenderPage_Close', None, pointer)
        document, page = open_pdf(source_root / 'testing/resources/rectangles.pdf')
        bitmap = bitmap_create(200, 300, 4, None, 0)
        pause = Pause(1, pause_now, None)
        started = start(bitmap, page, 0, 0, 200, 300, 0, 0, c.byref(pause))
        check('progressive_render_actually_pauses', started == 1, returned=started)
        check('generate_while_progressive_render_is_paused', generate(page) == 1)
        continued = continue_render(page, c.byref(pause))
        report['observations']['progressive_continue_after_edit'] = continued
        if args.expect_upgrade:
            check('stale_progressive_render_is_rejected', continued == 3, returned=continued)
        finish_render(page)
        bitmap_destroy(bitmap)
        close_page(page)
        close(document)

        # Preserve representative rendering results across the engine update.
        fixtures = ('rectangles.pdf', 'clip_path.pdf', 'hello_world.pdf',
                    'hello_world_2_pages_shared_resources_dict.pdf',
                    'hello_world_2_pages_split_streams.pdf',
                    'annotation_stamp_with_ap.pdf',
                    'annotation_highlight_square_with_ap.pdf')
        rendered = {}
        for name in fixtures:
            document, page = open_pdf(source_root / 'testing/resources' / name)
            rendered[name] = hashlib.sha256(pixels(page)).hexdigest()
            close_page(page)
            close(document)
        report['observations']['fixture_pixels_sha256'] = rendered
        if args.baseline_report:
            check('representative_fixture_pixels_match_preserved_runtime',
                  rendered == previous['observations']['fixture_pixels_sha256'])

        engineering = {}
        for sample in args.sample:
            before = sha256(sample)
            document, page = open_pdf(sample.resolve())
            samples = {}
            for rotation in range(4):
                samples[str(rotation)] = hashlib.sha256(pixels(page, 1200, 800, rotation)).hexdigest()
            close_page(page)
            close(document)
            check('engineering_input_unchanged_' + sample.stem, sha256(sample) == before)
            engineering[sample.name] = {'source_sha256': before, 'pixels_sha256': samples}
        report['observations']['engineering'] = engineering
        if args.baseline_report and engineering:
            check('engineering_pixels_match_preserved_runtime',
                  engineering == previous['observations']['engineering'])

        if args.expect_large_raw_images:
            # Reopen in an independent reader and compare both payload and paint.
            raw_path = output / 'image-encodings.pdf'
            saved_path = output / 'image-encodings-saved.pdf'
            rng = random.Random(2412)
            with fitz.open() as source:
                for kind in ('empty', 'null', 'solid', 'filtered'):
                    data = bytes(256 * 128 * 3) if kind == 'solid' else rng.randbytes(256 * 128 * 3)
                    sheet = source.new_page(width=256, height=128)
                    obj = sheet.insert_image(sheet.rect, pixmap=fitz.Pixmap(fitz.csRGB, 256, 128, data, False))
                    if kind == 'filtered':
                        source.update_stream(obj, zlib.compress(data, 1), compress=False)
                        source.xref_set_key(obj, 'Filter', '/FlateDecode')
                    else:
                        source.xref_set_key(obj, 'DecodeParms', 'null' if kind == 'null' else '<<>>')
                source.save(raw_path, deflate=False)
            document, page = open_pdf(raw_path)
            close_page(page)
            try:
                save(document, saved_path)
            finally:
                close(document)
            with fitz.open(raw_path) as before, fitz.open(saved_path) as after:
                check('image_encoding_page_count', len(before) == len(after) == 4)
                for index, kind in enumerate(('empty', 'null', 'solid', 'filtered')):
                    a, b = before[index], after[index]
                    original, result = a.get_images()[0], b.get_images()[0]
                    check('image_pixels_' + kind, a.get_pixmap().samples == b.get_pixmap().samples)
                    check('image_lossless_' + kind, before.xref_stream(original[0]) == after.xref_stream(result[0]))
                    expected_filter = 'FlateDecode' if kind in ('solid', 'filtered') else ''
                    check('image_filter_' + kind, result[8] == expected_filter)
                    if kind != 'solid':
                        check('image_bytes_' + kind,
                              before.xref_stream_raw(original[0]) == after.xref_stream_raw(result[0]))

        # A full save must remove filters only when the XMP payload is decoded.
        # Record both outcomes for historical DLLs to allow a before/after run.
        xml = b'<x:xmpmeta xmlns:x="adobe:ns:meta/">LYPDF metadata</x:xmpmeta>'
        for codec in ('FlateDecode', 'UnknownFilter'):
            raw = zlib.compress(xml)
            path = output / f'xmp-{codec}.pdf'
            with fitz.open() as fixture:
                fixture.new_page()
                fixture.set_xml_metadata(xml.decode())
                ref = fixture.xref_xml_metadata()
                fixture.update_stream(ref, raw, compress=False)
                fixture.xref_set_key(ref, 'Filter', '/' + codec)
                fixture.xref_set_key(ref, 'DecodeParms', '<< /Predictor 1 >>')
                fixture.save(path)
            document, page = open_pdf(path)
            saved = output / f'xmp-{codec}-saved.pdf'
            save(document, saved)
            close_page(page)
            close(document)
            with fitz.open(saved) as independent:
                ref = independent.xref_xml_metadata()
                data = independent.xref_stream_raw(ref)
                filter_value = independent.xref_get_key(ref, 'Filter')
                params = independent.xref_get_key(ref, 'DecodeParms')
                length = independent.xref_get_key(ref, 'Length')
                if codec == 'FlateDecode':
                    valid = data == xml and filter_value[0] == params[0] == 'null'
                else:
                    valid = (data == raw and filter_value == ('name', '/' + codec)
                             and params[0] == 'dict' and '/Predictor 1' in params[1])
                valid = valid and length == ('int', str(len(data)))
                report['observations']['xmp_' + codec] = valid
                if args.expect_maintenance:
                    check('xmp_roundtrip_' + codec, valid, filter=filter_value,
                          params=params, length=length)

        # Minimal AES-192 reproducer from upstream 982029caf385f3dca3ba8ed41760699472c9775f.
        objects = [
            b'<< /Type /Catalog /Pages 2 0 R /Title (Boom) >>',
            b'<< /Type /Pages /Count 0 >>',
            b'<< /Filter /Standard /V 4 /R 4 /Length 192 /P -1 '
            b'/O <' + b'0' * 64 + b'> '
            b'/U <07c6089e6a5a4cfda369cb59140603117c8ad7aa4d88702051656267591913cc> '
            b'/CF << /StdCF << /CFM /AESV2 /Length 192 >> >> /StmF /StdCF /StrF /StdCF >>']
        malformed = bytearray(b'%PDF-1.7\n')
        offsets = [0]
        for index, value in enumerate(objects, 1):
            offsets.append(len(malformed))
            malformed.extend(str(index).encode() + b' 0 obj\n' + value + b'\nendobj\n')
        xref = len(malformed)
        malformed.extend(b'xref\n0 4\n0000000000 65535 f\n')
        for offset in offsets[1:]:
            malformed.extend(f'{offset:010d} 00000 n\n'.encode())
        malformed.extend(b'trailer\n<< /Size 4 /Root 1 0 R /Encrypt 3 0 R >>\nstartxref\n'
                         + str(xref).encode() + b'\n%%EOF\n')
        malformed_path = output / 'unsupported-aes192.pdf'
        malformed_path.write_bytes(malformed)
        rejected = load(str(malformed_path).encode(), None)
        report['observations']['aes192_rejected'] = not bool(rejected)
        if rejected:
            close(rejected)
        if args.expect_upgrade:
            check('unsupported_aes192_rejected_without_crash', not rejected)

        for bits, encryption in ((128, fitz.PDF_ENCRYPT_AES_128), (256, fitz.PDF_ENCRYPT_AES_256)):
            path = output / f'aes{bits}.pdf'
            with fitz.open() as independent:
                independent.new_page(width=200, height=200)
                independent.save(path, encryption=encryption, owner_pw='owner', user_pw='user')
            document, page = open_pdf(path, b'user')
            saved = output / f'aes{bits}-saved.pdf'
            save(document, saved)
            close_page(page)
            close(document)
            document, page = open_pdf(saved, b'user')
            check(f'aes{bits}_render_after_save', len(pixels(page)) == 160000)
            close_page(page)
            close(document)
        destroy()
        dll_directory.close()
        report['passed'] = True
    except Exception as error:
        report['passed'] = False
        report['error'] = str(error)
    (output / 'report.json').write_text(json.dumps(report, ensure_ascii=False, indent=2), encoding='utf-8')
    print(json.dumps({'passed': report['passed'], 'checks': len(report['checks']),
                      'engine': report.get('engine'), 'error': report.get('error'),
                      'report': str(output / 'report.json')}, ensure_ascii=False))
    return 0 if report['passed'] else 1


if __name__ == '__main__':
    sys.exit(main())
