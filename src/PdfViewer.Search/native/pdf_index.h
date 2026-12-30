// SPDX-License-Identifier: GPL-3.0-only
#pragma once
#include <stddef.h>
#include <stdint.h>
#ifdef __cplusplus
extern "C" {
#endif
/* Private search component, Windows x64, ABI 7. One caller per handle.
 * No service, no filesystem entry points. Trusted, prechecked host buffers only.
 * The caller owns the input buffers. Keep pointers valid for the entire call.
 * On failure pdf_build and pdf_find return NULL. Discard the handle on errors.
 */
typedef struct PdfLab PdfLab;
uint32_t pdf_abi(void);
/* Little-endian packed input aligned to 2 bytes. Text: u32 code unit count +
 * UTF-16LE code units (no NUL). Header: 'PDF3',u32 file count,u32 directory count.
 * Each directory: text absolute folder,u32 direct file count,
 * then records (u64 bytes with 2 high bits of presence state, u64 UTC ticks, u64 file id, text leaf filename). Absolute folders use backslashes,
 * sorted by folder. Only unique, nonempty, local PDF file names. No trailing slash.
 * At most 256 MiB, 1.5M files, 500k nonempty direct parent folders.
 */
PdfLab *pdf_build(const uint8_t *manifest, size_t size);
/* Scope 0=leaf only or 1=path + leaf. Order 0=name,1=size,2=folder,3=UTC last write (ascending).
 * Query: UTF-16 (<=2048 units, <=16 whitespace-separated terms).
 * Response: u32 total, u32 returned, repeated (u64 packed bytes, u64 UTC ticks, u64 file id, text folder, text name).
 * Do not free. Valid until the next query or pdf_free on this handle.
 */
const uint8_t *pdf_find(PdfLab *h, const uint16_t *q, size_t units, uint32_t scope,
    uint32_t order, uint32_t offset, uint32_t limit, size_t *response_bytes);
/* All handles are ready local volume snapshots. Order bit 2 = reverse.
 * Result owned by the first handle. No pointers retained by the caller. */
const uint8_t *pdf_merge(PdfLab **handles,uint32_t n,const uint16_t *q,size_t units,
 uint32_t scope,uint32_t order,uint32_t offset,uint32_t limit,size_t *response_bytes);
/* Local estimate before allocating the response, excludes other heap usage. */
uint64_t pdf_index_bytes(const PdfLab *h);
void pdf_free(PdfLab *h);
/* Synchronous UTF-16 to initial map callback, no retained callback.
 * Search packet: repeated u16 flags, u16 length, UTF-16 units. Order 8 = relevance.
 * Flags in a packet: NOT=1, OR previous=2, literal=4, leaf=8, wildcard=16,
 * directory=32, drive anchored=64. The search option bit 0 enables folding. */
typedef int (__cdecl *PdfInitials)(const uint16_t*,int,uint8_t*);
int pdf_prepare(PdfLab *h,PdfInitials project);
/* Optional filter applied to the entire index before counting, ranking and paging.
 * Prefix is a drive or absolute directory without trailing slash, matched by component.
 * Flags: 1=local/synced, 2=empty range. UTC interval [start,until), until=0 disables time. */
typedef struct {
    const uint16_t *prefix;
    uint32_t units,flags;
    uint64_t start,until;
} PdfFilter;
const uint8_t *pdf_search(PdfLab **handles,uint32_t n,const uint16_t *packet,size_t units,
 uint32_t options,const PdfFilter *filter,uint32_t order,uint32_t offset,uint32_t limit,size_t *response_bytes);
/* Return the zero-based position without materializing every row. */
int32_t pdf_locate(PdfLab **handles,uint32_t n,const uint16_t *packet,size_t units,
 uint32_t options,const PdfFilter *filter,uint32_t order,const uint16_t *path,uint32_t length);
/* One displayed result. Work is aligned to 2 bytes and has at least 6*N bytes
 * for N=folder+1+name UTF-16 units of path. Returned byte mask starts at 4*N. */
int pdf_highlight(const uint16_t *packet,size_t units,uint32_t fuzzy,const uint16_t *path,
 uint32_t folder,uint32_t name,PdfInitials project,uint8_t *work,size_t bytes);
#ifdef __cplusplus
}
#endif
