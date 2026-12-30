// SPDX-License-Identifier: GPL-3.0-only
/* Windows x64 C17. Single-threaded, in-memory search, no filesystem calls.
 * Only the paired host may supply PDF3. Compare literal UTF-16 and fold ASCII.
 * Fold ASCII letters and preserve Han/BMP units. Keep original strings for display.
 */
#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#include <windows.h>
#include <stdlib.h>
#include <string.h>
#include "pdf_index.h"

typedef uint32_t U32;
typedef uint64_t U64;
typedef uint16_t Ch;
typedef unsigned char Byte;
enum { MAX_FILES = 1500000, MAX_DIRS = 500000, MAX_TERM_COUNT = 16, MAX_QUERY = 2048 };
typedef struct { U32 off, n; } Slice;
typedef struct { Slice s; U64 sig; } Name;
typedef struct { Slice s; U32 first, end; } Dir;
typedef struct { U64 size, modified, file_id; U32 dir, name; } Row;
typedef struct { U64 raw,folded,initials,joined; U32 len,phonetic,shortened; } Extra;
struct PdfLab {
    U32 count, groups, names, chars, name_cap;
    Row *row;
    Name *name;
    Dir *dir;
    Ch *pool;
    U32 *order[4]; /* name, size, directory, last write UTC */
    uint16_t *flags;
    Byte *keep, *out;
    size_t cap;
    Extra *extra;
    Ch *compact;
    Byte *phon,*joined;
    U64 *scores;
    U32 *ranked;
};
typedef struct { const Byte *p; size_t at, size; } Reader;
static int take(Reader *r, void *v, size_t n) {
    if (n > r->size-r->at) return 0;
    memcpy(v,r->p+r->at,n); r->at+=n;
    return 1;
}
static int read_slice(Reader *r, Slice *s, U32 max) {
    if (!take(r,&s->n,4) || !s->n || s->n>max || s->n*2>r->size-r->at) return 0;
    s->off=(U32)(r->at/2); r->at+=s->n*2;
    return 1;
}
static inline Ch lower(Ch c) {
    return (Ch)(c + ((U32)(c-'A')<=25u ? 32 : 0));
}
/* Character and adjacent-pair signatures are rejection filters only.
 * Every potential hit still gets an exact substring comparison. */
static inline U64 bit(U32 k) { return 1ull << ((k*2654435761u)>>26); }
static U64 signature(const Ch *p, U32 n) {
    U64 m=0;
    U32 prev=0;
    for (U32 i=0; i<n; ++i) {
        U32 x=lower(p[i]);
        m |= bit(x);
        if (i) m |= bit((prev<<16)|x);
        prev=x;
    }
    return m;
}
static U32 intern(PdfLab *h, const Ch *source, Slice s, U32 *slots, U32 mask) {
    const Ch *p=source+s.off;
    U32 hash=2166136261u;
    for (U32 i=0;i<s.n;++i) {
        if (!p[i] || p[i]=='\\') return UINT32_MAX;
        hash=(hash ^ p[i])*16777619u;
    }
    U32 j=(hash^(hash>>16))&mask;
    while (slots[j]) {
        U32 id=slots[j]-1;
        Slice existing=h->name[id].s;
        if (s.n==existing.n && !memcmp(source+existing.off,p,s.n*2)) return id;
        j=(j+1)&mask;
    }
    U32 id=h->names++;
    h->name[id]=(Name){s,signature(p,s.n)};
    h->chars+=s.n;
    slots[j]=id+1;
    return id;
}
static void pack(Ch *dest, U32 *cursor, const Ch *source, Slice *s) {
    memcpy(dest+*cursor,source+s->off,s->n*2);
    s->off=*cursor; *cursor+=s->n;
}
static int load(PdfLab *h, Reader *r, U32 *slots, U32 mask) {
    const Ch *source=(const Ch *)r->p;
    U32 cursor=0;
    for (U32 g=0;g<h->groups;++g) {
        Dir *d=h->dir+g;
        U32 amount;
        if (!read_slice(r,&d->s,32767) || !take(r,&amount,4) ||
            !amount || amount>h->count-cursor) return 0;
        const Ch *p=source+d->s.off;
        for (U32 j=0;j<d->s.n;++j) if (!p[j]) return 0;
        h->chars+=d->s.n;
        d->first=cursor; d->end=cursor+amount;
        while (cursor<d->end) {
            Row *f=h->row+cursor++;
            Slice s;
            if (!take(r,&f->size,8) || !take(r,&f->modified,8) || !take(r,&f->file_id,8) ||
                !read_slice(r,&s,255)) return 0;
            f->dir=g; f->name=intern(h,source,s,slots,mask);
            if (f->name==UINT32_MAX) return 0;
        }
    }
    return cursor==h->count && r->at==r->size;
}
static int copy_pool(PdfLab *h, const Ch *source) {
    h->pool=malloc(h->chars*sizeof(Ch));
    if (!h->pool) return 0;
    U32 cursor=0;
    for (U32 d=0;d<h->groups;++d) pack(h->pool,&cursor,source,&h->dir[d].s);
    for (U32 n=0;n<h->names;++n) pack(h->pool,&cursor,source,&h->name[n].s);
    return cursor==h->chars;
}

/* A monotone prefix key. Stop at the first non-ASCII unit and fall back
 * to the actual UTF-16 comparison within ties, including arbitrary CJK names. */
static U64 prefix(const Ch *p,U32 n) {
    U64 key=0;
    if (n>8) n=8;
    for (U32 i=0;i<n;++i) {
        Ch c=lower(p[i]);
        key|=(U64)(c<128 ? c : 128) << (56-8*i);
        if (c>=128) break;
    }
    return key;
}
static int __cdecl cmp_name(void *ctx, const void *x, const void *y) {
    const PdfLab *h=ctx;
    U32 a=*(const U32*)x, b=*(const U32*)y;
    U32 f=h->row[a].name, g=h->row[b].name;
    if (f!=g) {
        Slice u=h->name[f].s, v=h->name[g].s;
        for (U32 i=0;i<u.n && i<v.n;++i) {
            int diff=(int)lower(h->pool[u.off+i])-(int)lower(h->pool[v.off+i]);
            if (diff) return diff;
        }
        if (u.n!=v.n) return u.n<v.n ? -1 : 1;
    }
    /* Input is grouped in ordinal directory order. */
    return (a>b)-(a<b);
}
/* Stable LSD radix for 64-bit sort keys. Four passes leave results in ids. */
static void radix(U32 *ids, U32 *tmp, const U64 *key, U32 n, U32 *hist) {
    for (U32 shift=0;shift<64;shift+=16) {
        memset(hist,0,65536*sizeof(U32));
        for (U32 i=0;i<n;++i) ++hist[(key[ids[i]]>>shift)&65535];
        U32 total=0;
        for (U32 b=0;b<65536;++b) {
            U32 count=hist[b]; hist[b]=total; total+=count;
        }
        for (U32 i=0;i<n;++i) {
            U32 id=ids[i];
            tmp[hist[(key[id]>>shift)&65535]++]=id;
        }
        U32 *swap=ids; ids=tmp; tmp=swap;
    }
}
static int sort_rows(PdfLab *h) {
    U32 n=h->count, *by_name=h->order[0], *by_size=h->order[1], *by_path=h->order[2];
    U64 *key=malloc(n*sizeof(*key));
    U32 *hist=malloc((h->groups>65536?h->groups:65536)*sizeof(U32));
    if (!key || !hist) { free(key); free(hist); return 0; }
    for (U32 i=0;i<n;++i) {
        Slice s=h->name[h->row[i].name].s;
        key[i]=prefix(h->pool+s.off,s.n); by_name[i]=i;
    }
    radix(by_name,by_path,key,n,hist);
    for (U32 i=0;i<n;) {
        U32 j=i+1, first=h->row[by_name[i]].name;
        int diff=0;
        while (j<n && key[by_name[j]]==key[by_name[i]]) {
            diff|=first!=h->row[by_name[j]].name; ++j;
        }
        if (diff) qsort_s(by_name+i,j-i,sizeof(U32),cmp_name,h);
        i=j;
    }
    for (U32 i=0;i<n;++i) { key[i]=h->row[i].size & UINT64_C(0x3fffffffffffffff); by_size[i]=by_name[i]; }
    radix(by_size,by_path,key,n,hist);
    /* Stable through all eight bytes, including subsecond ties. Reuse the same scratch space. */
    for (U32 i=0;i<n;++i) { key[i]=h->row[i].modified; h->order[3][i]=by_name[i]; }
    radix(h->order[3],by_path,key,n,hist);
    for (U32 d=0;d<h->groups;++d) hist[d]=h->dir[d].first;
    int identity=1;
    for (U32 i=0;i<n;++i) {
        U32 id=by_name[i], pos=hist[h->row[id].dir]++;
        by_path[pos]=id;
        identity&=(pos==id);
    }
    if (identity) { free(by_path); h->order[2]=NULL; }
    free(hist); free(key);
    return 1;
}
uint32_t pdf_abi(void) { return 7; }
void pdf_free(PdfLab *h) {
    if (!h) return;
    for(int j=0;j<4;++j) free(h->order[j]);
    free(h->extra); free(h->compact); free(h->phon); free(h->joined);
    free(h->scores); free(h->ranked);
    free(h->keep); free(h->flags); free(h->out); free(h->pool);
    free(h->name); free(h->row); free(h->dir); free(h);
}
PdfLab *pdf_build(const Byte *manifest, size_t size) {
    if (!manifest || ((uintptr_t)manifest&1) || size>256ull*1024*1024 || size<12) return NULL;
    Reader r={manifest,0,size};
    U32 magic,n,groups;
    if (!take(&r,&magic,4) || magic!=0x33464450u || !take(&r,&n,4) || !take(&r,&groups,4) ||
        !n || n>MAX_FILES || !groups || groups>MAX_DIRS || groups>n || n*30ull+groups*10ull>size-12) return NULL;
    PdfLab *h=calloc(1,sizeof(*h));
    if (!h) return NULL;
    h->count=n; h->groups=groups; h->name_cap=n;
    h->row=malloc(n*sizeof(Row)); h->dir=malloc(groups*sizeof(Dir));
    h->name=malloc(n*sizeof(Name));
    U32 cap=1;
    while (cap<n*2) cap<<=1;
    U32 *slots=calloc(cap,sizeof(U32));
    int ok=h->row && h->dir && h->name && slots && load(h,&r,slots,cap-1);
    free(slots);
    if (!ok) goto fail;
    if (h->names<n) {
        Name *p=realloc(h->name,h->names*sizeof(Name));
        if (p) { h->name=p; h->name_cap=h->names; }
    }
    if (!copy_pool(h,(const Ch *)manifest)) goto fail;
    for (int j=0;j<4;++j) {
        h->order[j]=malloc(n*sizeof(U32));
        if (!h->order[j]) goto fail;
    }
    if (!sort_rows(h)) goto fail;
    h->flags=malloc(h->names*sizeof(uint16_t)); h->keep=malloc(n);
    if (!h->flags || !h->keep) goto fail;
    return h;
fail:
    pdf_free(h);
    return NULL;
}
uint64_t pdf_index_bytes(const PdfLab *h) {
    if (!h) return 0;
    return sizeof(*h) + h->count*(sizeof(Row)+1+sizeof(U32)*(h->order[2]?4:3))
         + h->names*sizeof(uint16_t) + h->groups*sizeof(Dir)
         + h->name_cap*sizeof(Name) + h->chars*sizeof(Ch)
         + (h->extra ? ((size_t)h->groups+h->names)*sizeof(Extra) + (size_t)h->chars*4
             + h->names*sizeof(U64) + h->count*sizeof(U32) : 0);
}

typedef struct { const Ch *p; U32 n, slash; U64 sig; } Term;
static int blank(Ch c) {
    return (c>=9 && c<=13) || c==32 || c==0x85 || c==0xa0 || c==0x1680 ||
           (c>=0x2000 && c<=0x200a) || c==0x2028 || c==0x2029 || c==0x202f ||
           c==0x205f || c==0x3000;
}
static int terms(const Ch *q, size_t n, Ch *buffer, Term *t, U32 *count) {
    *count=0;
    if (!n) return 1;
    int len=(int)n;
    memcpy(buffer,q,n*sizeof(Ch));
    U32 i=0;
    while (i<(U32)len) {
        while (i<(U32)len && blank(buffer[i])) ++i;
        if (i==(U32)len) break;
        if (*count>=MAX_TERM_COUNT) return 0;
        U32 begin=i, slash=0;
        while (i<(U32)len && !blank(buffer[i])) {
            if (!buffer[i]) return 0;
            buffer[i]=lower(buffer[i]);
            if (buffer[i]=='\\') slash=i-begin+1;
            ++i;
        }
        t[*count]=(Term){buffer+begin,i-begin,slash,signature(buffer+begin,i-begin)};
        ++*count;
    }
    return 1;
}
static inline int same(const Ch *p,const Ch *q,U32 n) {
    for (U32 i=0;i<n;++i) if (lower(p[i])!=q[i]) return 0;
    return 1;
}
static inline int contains(const Ch *p,U32 n,const Term *t) {
    if (n<t->n) return 0;
    const Ch *q=t->p;
    U32 m=t->n;
    for (U32 i=0;i<=n-m;++i) {
        if (lower(p[i])==q[0] && same(p+i+1,q+1,m-1)) return 1;
    }
    return 0;
}
/* Match a term spanning the directory/leaf boundary without a joined path. */
static int crosses(const PdfLab *h,Slice dir,Slice leaf,const Term *t) {
    if (!t->slash) return 0;
    U32 a=t->slash-1,b=t->n-t->slash;
    return a<=dir.n && b<=leaf.n &&
        same(h->pool+dir.off+dir.n-a,t->p,a) &&
        same(h->pool+leaf.off,t->p+t->slash,b);
}
static U32 filter(PdfLab *h,const Term *t,U32 k,U32 path) {
    U32 full=(1u<<k)-1, slashes=0, total=0;
    for (U32 j=0;j<k;++j) if (t[j].slash) slashes|=1u<<j;
    /* Per-query flags are recomputed, never cache query results. */
    for (U32 i=0;i<h->names;++i) {
        const Name *s=h->name+i;
        U32 hit=0;
        for (U32 j=0;j<k;++j) {
            if ((s->sig&t[j].sig)==t[j].sig &&
                contains(h->pool+s->s.off,s->s.n,t+j)) hit|=1u<<j;
        }
        h->flags[i]=(uint16_t)hit;
    }
    for (U32 g=0;g<h->groups;++g) {
        const Dir *d=h->dir+g;
        U32 need=full;
        if (path) for (U32 j=0;j<k;++j) {
            if (contains(h->pool+d->s.off,d->s.n,t+j)) need&=~(1u<<j);
        }
        if (!need) {
            memset(h->keep+d->first,1,d->end-d->first);
            total+=d->end-d->first;
        } else if (path && (slashes&need)) {
            for (U32 i=d->first;i<d->end;++i) {
                U32 id=h->row[i].name, missing=need & ~(U32)h->flags[id];
                for (U32 j=0;missing && j<k;++j) {
                    if ((missing&(1u<<j)) && crosses(h,d->s,h->name[id].s,t+j))
                        missing&=~(1u<<j);
                }
                h->keep[i]=(Byte)(missing==0); total+=h->keep[i];
            }
        } else {
            for (U32 i=d->first;i<d->end;++i) {
                h->keep[i]=(Byte)((h->flags[h->row[i].name]&need)==need);
                total+=h->keep[i];
            }
        }
    }
    return total;
}
static int reserve(PdfLab *h,size_t required) {
    if (required<=h->cap) return 1;
    size_t next=h->cap ? h->cap : 4096;
    while (next<required) next*=2;
    Byte *p=realloc(h->out,next);
    if (!p) return 0;
    h->out=p; h->cap=next;
    return 1;
}
static Byte *write_slice(Byte *p,const Ch *pool,Slice s) {
    memcpy(p,&s.n,4); memcpy(p+4,pool+s.off,s.n*2);
    return p+4+s.n*2;
}
/* Sorted merge of independently replaceable volume indexes. */
typedef struct {
    PdfLab *h; const U32 *perm; U32 pos,id; int ready; U32 end;
} Cursor;
static void advance(Cursor *c,int desc,U32 filtered) {
    while (c->pos<c->end) {
        U32 p=desc ? c->h->count-1-c->pos : c->pos;
        ++c->pos;
        c->id=c->perm ? c->perm[p] : p;
        if (!filtered || c->h->keep[c->id]) { c->ready=1; return; }
    }
    c->ready=0;
}
static int compare_text(const PdfLab *a,Slice x,const PdfLab *b,Slice y,int fold) {
    const Ch *p=a->pool+x.off, *q=b->pool+y.off;
    for (U32 k=0;k<x.n && k<y.n;++k) {
        int d=fold ? (int)lower(p[k])-(int)lower(q[k]) : (int)p[k]-(int)q[k];
        if (d) return d;
    }
    return (int)x.n-(int)y.n;
}
static int compare_hit(const Cursor *a,const Cursor *b,U32 kind) {
    const Row *x=a->h->row+a->id, *y=b->h->row+b->id;
    if (kind==3 && x->modified!=y->modified) return x->modified<y->modified?-1:1;
    if (kind==1) {
        const U64 mask=UINT64_C(0x3fffffffffffffff);
        U64 aSize=x->size&mask, bSize=y->size&mask;
        if(aSize!=bSize)return aSize<bSize?-1:1;
    }
    if (kind==2) {
        int d=compare_text(a->h,a->h->dir[x->dir].s,b->h,b->h->dir[y->dir].s,0);
        if (d) return d;
    }
    int d=compare_text(a->h,a->h->name[x->name].s,b->h,b->h->name[y->name].s,1);
    if (d) return d;
    return compare_text(a->h,a->h->dir[x->dir].s,b->h,b->h->dir[y->dir].s,0);
}
static Cursor *first_hit(Cursor *list,U32 n,U32 mode,int desc,int ranked) {
        Cursor *best=NULL;
        for (U32 i=0;i<n;++i) {
            if (!list[i].ready) continue;
            if(!best){best=list+i;continue;}
            if(ranked){
                int d=(int)list[i].h->keep[list[i].id]-(int)best->h->keep[best->id];
                if(d!=0){if(d<0)best=list+i;continue;}
            }
            if(desc?compare_hit(list+i,best,mode)>0:compare_hit(list+i,best,mode)<0) best=list+i;
        }
        return best;
}
static const Byte *render(Cursor *list,U32 n,U32 mode,int desc,U32 k,U32 total,U32 offset,U32 limit,size_t *bytes,int ranked){
    U32 count=offset<total ? total-offset : 0;
    if (count>limit) count=limit;
    PdfLab *owner=list[0].h;
    if (!reserve(owner,8)) return NULL;
    memcpy(owner->out,&total,4); memcpy(owner->out+4,&count,4);
    size_t written=8;
    for (U32 used=0;used<count;) {
        Cursor *best=first_hit(list,n,mode,desc,ranked);
        if (!best) return NULL;
        if (offset) --offset;
        else {
            const PdfLab *h=best->h;
            const Row *r=h->row+best->id;
            Slice dir=h->dir[r->dir].s, name=h->name[r->name].s;
            size_t end=written+32+(dir.n+name.n)*2ull;
            if (end>INT32_MAX || !reserve(owner,end)) return NULL;
            Byte *p=owner->out+written;
            memcpy(p,&r->size,8); memcpy(p+8,&r->modified,8); memcpy(p+16,&r->file_id,8);
            p=write_slice(p+24,h->pool,dir);
            write_slice(p,h->pool,name);
            written=end; ++used;
        }
        advance(best,desc,k);
    }
    *bytes=written;
    return owner->out;
}

const Byte *pdf_merge(PdfLab **indexes,U32 n,const Ch *q,size_t units,U32 scope,U32 order,
                      U32 offset,U32 limit,size_t *bytes) {
    if (!bytes) return NULL;
    *bytes=0;
    if (!indexes || !n || n>32 || units>MAX_QUERY || (units && !q) ||
        scope>1 || order>7 || limit>MAX_FILES) return NULL;
    U32 mode=order&3, total=0, k;
    int desc=(order&4)!=0;
    Ch buffer[MAX_QUERY*2]; Term t[MAX_TERM_COUNT];
    Cursor list[32];
    if (!terms(q,units,buffer,t,&k)) return NULL;
    for (U32 i=0;i<n;++i) {
        PdfLab *h=indexes[i];
        if (!h) return NULL;
        U32 hits=k ? filter(h,t,k,scope) : h->count;
        total+=hits;
        list[i]=(Cursor){h,h->order[mode],0,0,0,h->count};
        if (hits) advance(list+i,desc,k);
    }
    return render(list,n,mode,desc,k,total,offset,limit,bytes,0);
}
const Byte *pdf_find(PdfLab *h,const Ch *q,size_t units,U32 scope,U32 order,
                     U32 offset,U32 limit,size_t *bytes) {
    return pdf_merge(&h,1,q,units,scope,order,offset,limit,bytes);
}

#include "search.inc"
