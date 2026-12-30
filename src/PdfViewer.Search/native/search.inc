// SPDX-License-Identifier: GPL-3.0-only
/* Local query engine. Signatures only reject impossible strings. Confirm all hits.
 * Extra is sized per distinct leaf or directory, never per expanded absolute path. */
enum { NEG=1, ALT=2, LITERAL=4, LEAF=8, WILD=16, PATH=32, DRIVE=64 };
enum { EXACT=1, START=2, PART=3, FOLDED=4, CONTINUED=5, LONG_FOLDED=6,
       PHONETIC=7, MIXED=8, DIRONLY=9, GUARD=10 };
typedef struct {
    Term raw,flat;
    U32 flags,py,extension,drawing;
} Word;
static inline int delimiter(Ch c){
    return blank(c)||c=='-'||c=='_'||c=='.'||c==0x00b7||c==0x30fb||
      c==0xff0d||c==0xff3f||c==0xff0e||c==0x2212||(c>=0x2010&&c<=0x2015);
}
static inline Ch narrow(Ch c){
    if((c>=0xff10&&c<=0xff19)||(c>=0xff21&&c<=0xff3a)||(c>=0xff41&&c<=0xff5a))c=(Ch)(c-0xfee0);
    return lower(c);
}
static inline int pdf_ext(const Ch *s,U32 n){
    return n>=4 && s[n-4]=='.' && lower(s[n-3])=='p' && lower(s[n-2])=='d' && lower(s[n-1])=='f';
}
static inline U64 sig8(const Byte *s,U32 n){
    U64 v=0; U32 last=0;
    for(U32 i=0;i<n;i++){
        U32 c=s[i]; v|=bit(c); if(i)v|=bit((last<<16)|c);last=c;
    }
    return v;
}
static int enrich(PdfLab *h,Extra *e,Slice s,int leaf,PdfInitials project){
    const Ch *p=h->pool+s.off;
    Ch *z=h->compact+s.off;
    Byte *a=h->phon+s.off,*b=h->joined+s.off;
    U32 n=s.n-(leaf && pdf_ext(p,s.n)?4u:0u),j=0,r=0,m=0;
    if(!project(p,(int)n,a))return 0;
    for(U32 i=0;i<n;i++){
        Byte initial=a[i];
        int skip=delimiter(p[i]); Ch raw=lower(p[i]),v=narrow(raw);
        if(!skip)z[j++]=v;
        if(initial==1)continue; /* second unit of a surrogate pair */
        a[r++]=initial?initial:(Byte)((raw>='a'&&raw<='z')||(raw>='0'&&raw<='9')?raw:0);
        if(!skip)b[m++]=initial?initial:(Byte)((v>='a'&&v<='z')||(v>='0'&&v<='9')?v:0);
    }
    e->len=j;e->phonetic=r;e->shortened=m;
    e->raw=signature(p,s.n);e->folded=signature(z,j);
    e->initials=sig8(a,r);e->joined=sig8(b,m);
    return 1;
}
int pdf_prepare(PdfLab *h,PdfInitials project){
    if(!h||!project||h->extra)return 0;
    h->extra=calloc((size_t)h->groups+h->names,sizeof(Extra));
    h->compact=malloc((size_t)h->chars*sizeof(Ch));
    h->phon=malloc(h->chars);h->joined=malloc(h->chars);
    h->scores=malloc(h->names*sizeof(U64)); h->ranked=malloc(h->count*sizeof(U32));
    if(!h->extra||!h->compact||!h->phon||!h->joined||!h->scores||!h->ranked)return 0;
    for(U32 i=0;i<h->groups;i++)if(!enrich(h,h->extra+i,h->dir[i].s,0,project))return 0;
    for(U32 i=0;i<h->names;i++)if(!enrich(h,h->extra+h->groups+i,h->name[i].s,1,project))return 0;
    return 1;
}
static int decode(const Ch *q,size_t len,Ch *raw,Ch *flat,Word *words,U32 *count,U32 fuzzy){
    size_t at=0;U32 used=0;*count=0;
    while(at<len){
        if(len-at<2||*count>=MAX_TERM_COUNT)return 0;
        U32 flags=q[at++],n=q[at++],slash=0,joined=0,run=0,py=0,ascii=1,letter=0;
        if(!n || n>len-at || used+n>MAX_QUERY || flags>127 || (!*count&&(flags&ALT)))return 0;
        Ch *p=raw+used,*z=flat+used;
        for(U32 i=0;i<n;i++){p[i]=lower(q[at++]);if(!p[i])return 0;if(p[i]=='\\')slash=i+1;}
        U32 hasExt=pdf_ext(p,n)?1u:0u;
        U32 upto=hasExt?n-4:n;
        if(!(flags&(LITERAL|WILD|PATH))){
            for(U32 i=0;i<upto;i++){
                if(fuzzy&&delimiter(p[i]))continue;
                Ch c=fuzzy?narrow(p[i]):p[i]; z[joined++]=c;
                if(c>='a'&&c<='z'){letter=1;if(++run>=2)py=1;}
                else{run=0;if(c<'0'||c>'9')ascii=0;}
            }
        }
        U64 sig=signature(z,joined);
        words[*count]=(Word){{p,n,slash,signature(p,n)},{z,joined,0,sig},flags,py&&ascii,hasExt,
            fuzzy && !hasExt && ascii && letter && joined && z[joined-1]>='0' && z[joined-1]<='9'};
        ++*count;used+=n;
    }
    return 1;
}
static inline U32 scalar_width(const Ch *p,U32 n){
    return n>=2&&p[0]>=0xd800&&p[0]<=0xdbff&&p[1]>=0xdc00&&p[1]<=0xdfff ? 2u:1u;
}
/* Greedy glob, no recursion and no regular expression backtracking. */
static int trace_glob(const Ch *p,U32 n,const Ch *q,U32 m,Byte *marks){
    U32 i=0,j=0,star=0,at=0;
    while(i<n){
        if(j<m && q[j]=='*'){star=++j;at=i;continue;}
        if(j<m && q[j]=='?' && p[i]!='\\'){i+=scalar_width(p+i,n-i);j++;continue;}
        if(j<m && q[j]==lower(p[i])){if(marks)marks[i]=1;i++;j++;continue;}
        if(!star||at==n||p[at]=='\\')return 0;
        if(marks)memset(marks+at,0,i-at);
        at+=scalar_width(p+at,n-at);i=at;j=star;
    }
    while(j<m&&q[j]=='*')j++;
    return j==m;
}
static U32 wildcard_units(const Ch *p,U32 n,const Ch *q,U32 m,int ext){
    return pdf_ext(p,n)&&!ext&&!(m>=2 && q[m-2]=='.' && q[m-1]=='*')?n-4:n;
}
static int wildcard(const Ch *p,U32 n,const Ch *q,U32 m,int ext){
    return trace_glob(p,wildcard_units(p,n,q,m,ext),q,m,NULL);
}
static inline int initial_hit(const Byte *a,U32 n,const Term *t){
    if(n<t->n)return 0;
    for(U32 i=0;i<=n-t->n;i++){
        if(a[i]!=t->p[0])continue;
        U32 j=1;while(j<t->n&&a[i+j]==t->p[j])j++;
        if(j==t->n)return 1;
    }
    return 0;
}
/* For drawing codes only, compare the original neighbors, not a compacted copy:
 * a space before a date is a real boundary. Preserve the raw match set. */
static inline int code_unit(Ch c){
    c=narrow(c);
    return (c>='0' && c<='9') || (c>='a' && c<='z');
}
static U32 drawing_grade(const Ch *p,U32 n,const Word *w,U32 grade){
    const Term *t=&w->raw;
    if(grade!=FOLDED){
        for(U32 i=0;i+t->n<=n;i++){
            if((i && code_unit(p[i-1])) || (i+t->n<n && code_unit(p[i+t->n])))continue;
            if(same(p+i,t->p,t->n))return i?PART:START;
        }
    }
    t=&w->flat;
    for(U32 i=0;i+t->n<=n;i++){
        if(narrow(p[i])!=t->p[0] || (i && code_unit(p[i-1])))continue;
        U32 j=i,k=0;
        while(j<n && k<t->n){
            if(delimiter(p[j])){j++;continue;}
            if(narrow(p[j])!=t->p[k])break;
            j++; k++;
        }
        if(k==t->n && (j==n || !code_unit(p[j])))return FOLDED;
    }
    return grade==FOLDED?LONG_FOLDED:CONTINUED;
}
static U32 evaluate(const PdfLab *h,Slice s,const Extra *x,const Word *w,int leaf,U32 fuzzy){
    const Ch *p=h->pool+s.off;const Term *t=&w->raw;
    if(w->flags&PATH)return 0;
    if(!leaf && (w->flags&(LEAF|WILD)))return 0;
    if(w->flags&WILD)return wildcard(p,s.n,t->p,t->n,w->extension)?PART:0;
    if((x->raw&t->sig)==t->sig && s.n>=t->n){
        if(same(p,t->p,t->n)){
            if(s.n==t->n||(leaf&&s.n==t->n+4&&pdf_ext(p,s.n)))return EXACT;
            return leaf&&w->drawing?drawing_grade(p,s.n,w,START):START;
        }
        if(contains(p+1,s.n-1,t))return leaf&&w->drawing?drawing_grade(p,s.n,w,PART):PART;
    }
    if(w->flags&LITERAL)return 0;
    t=&w->flat;if(!t->n)return 0;
    if(fuzzy && (x->folded&t->sig)==t->sig && contains(h->compact+s.off,x->len,t))
        return leaf&&w->drawing?drawing_grade(p,s.n-(pdf_ext(p,s.n)?4u:0u),w,FOLDED):FOLDED;
    if(w->py){
        U64 sig=fuzzy?x->joined:x->initials;
        if((sig&t->sig)==t->sig && initial_hit((fuzzy?h->joined:h->phon)+s.off,
                 fuzzy?x->shortened:x->phonetic,t))return PHONETIC;
    }
    return 0;
}
/* Path selectors are neutral for ranking. A trailing slash is a real component boundary. */
static int folder_at(const Ch *p,U32 n,const Word *w){
    if(w->flags&LEAF)return -1;
    const Term *t=&w->raw;
    if(w->flags&WILD){
        if(!t->slash)return -1;
        U32 cut=t->slash-1;
        if(w->flags&DRIVE)return trace_glob(p,n,t->p,cut,NULL)?0:-1;
        if(!cut)return (int)n;
        for(U32 i=0;i<n;i++)
            if((p[i]=='\\'||i==0||p[i-1]=='\\')&&trace_glob(p+i,n-i,t->p,cut,NULL))return (int)i;
        return -1;
    }
    U32 m=t->n;
    int boundary=t->p[m-1]=='\\';
    if(boundary){m--;if(!m)return (int)n;}
    for(U32 i=0;i+m<=n;i++){
        if(i&&(w->flags&DRIVE))break;
        if((!boundary || i+m==n || p[i+m]=='\\') && same(p+i,t->p,m))return (int)i;
    }
    return -1;
}
static U32 grade(const PdfLab *h,Slice dir,const Row *row,const Word *w,U32 k,U32 paths){
    U64 scores=h->scores[row->name];
    U32 strongest=0,group=0,usedDir=0;
    for(U32 j=0;j<k;j++){
        const Word *word=w+j;U32 flags=word->flags;
        U32 hit=(U32)(scores>>(j*4))&15u;
        int folder=(paths&(1u<<j))!=0;
        if(flags&PATH){
            const Term *t=&word->raw;
            Slice leaf=h->name[row->name].s;
            if((flags&WILD)&&folder&&t->slash<t->n)
                folder=wildcard(h->pool+leaf.off,leaf.n,t->p+t->slash,t->n-t->slash,word->extension);
            if(!(flags&(WILD|LEAF))&&!folder&&t->slash && (!(flags&DRIVE)||t->slash==dir.n+1))
                folder=crosses(h,dir,leaf,t);
            hit=folder?GUARD:0;
        }else if(!hit&&folder)hit=DIRONLY;
        if(flags&NEG)hit=hit?0:GUARD;
        if(hit&&(!group||hit<group))group=hit;
        if(j+1<k&&(w[j+1].flags&ALT))continue;
        if(!group)return 0;
        if(group==DIRONLY)usedDir=1;
        else if(group<DIRONLY&&strongest<group)strongest=group;
        group=0;
    }
    if(usedDir)return strongest?MIXED:DIRONLY;
    return strongest?strongest:DIRONLY;
}
static inline int in_scope(const Ch *dir,U32 n,const PdfFilter *f){
    if(!f || !f->units)return 1;
    U32 m=f->units;
    if(n<m || (n>m && dir[m]!='\\'))return 0;
    if(!memcmp(dir,f->prefix,m*sizeof(Ch)))return 1;
    return CompareStringOrdinal((LPCWCH)dir,(int)m,(LPCWCH)f->prefix,(int)m,TRUE)==CSTR_EQUAL;
}
static inline int allowed(const Row *row,const PdfFilter *f){
    return !f || ((!(f->flags&1) || (row->size>>62)<2) &&
        (!f->until || (row->modified>=f->start && row->modified<f->until)));
}
static U32 pick(PdfLab *h,const Word *w,U32 k,U32 fuzzy,int rank,const PdfFilter *f){
    U32 bins[GUARD+1]={0},total=0;
    if(f && (f->flags&2))return 0;
    if(k)for(U32 i=0;i<h->names;i++){
        U64 score=0;const Name *s=h->name+i;
        for(U32 j=0;j<k;j++)score|=(U64)evaluate(h,s->s,h->extra+h->groups+i,w+j,1,fuzzy)<<(4*j);
        h->scores[i]=score;
    }
    for(U32 i=0;i<h->groups;i++){
        const Dir *d=h->dir+i;
        if(!in_scope(h->pool+d->s.off,d->s.n,f)){
            memset(h->keep+d->first,0,d->end-d->first);
            continue;
        }
        U32 paths=0;
        for(U32 j=0;j<k;j++){
            if(w[j].flags&PATH){
                if(folder_at(h->pool+d->s.off,d->s.n,w+j)>=0)paths|=1u<<j;
            }else if(evaluate(h,d->s,h->extra+i,w+j,0,fuzzy))paths|=1u<<j;
        }
        for(U32 a=d->first;a<d->end;a++){
            const Row *row=h->row+a;
            U32 r=allowed(row,f)?(k?grade(h,d->s,row,w,k,paths):EXACT):0;
            h->keep[a]=(Byte)r;bins[r]++;total+=r!=0;
        }
    }
    if(rank&&total){
        U32 pos[GUARD+1]={0};
        for(U32 i=2;i<=GUARD;i++)pos[i]=pos[i-1]+bins[i-1];
        for(U32 i=0;i<h->count;i++){
            U32 id=h->order[0][i],r=h->keep[id];
            if(r)h->ranked[pos[r]++]=id;
        }
    }
    return total;
}
static const Byte *search_core(PdfLab **indexes,U32 n,const Ch *packet,size_t units,U32 options,const PdfFilter *f,
                       U32 order,U32 offset,U32 limit,size_t *bytes,const Ch *path,U32 length,int32_t *position){
    if(!bytes)return NULL;
    *bytes=0;
    if(!indexes||!n||n>32||units>MAX_QUERY+2*MAX_TERM_COUNT||(!packet&&units)||
       options>1||order>8||limit>MAX_FILES||
       (f && (f->units>32767 || (f->units&&!f->prefix) || f->flags>3)))return NULL;
    Ch raw[MAX_QUERY],flat[MAX_QUERY];Word w[MAX_TERM_COUNT];U32 k;
    if(!decode(packet,units,raw,flat,w,&k,options))return NULL;
    int ranked=order==8&&k!=0;
    U32 filtered=k!=0 || f!=NULL;
    U32 mode=order==8?0:order&3,total=0;
    int desc=(order&4)!=0;
    Cursor list[32];
    for(U32 i=0;i<n;i++){
        PdfLab *h=indexes[i]; if(!h||!h->extra)return NULL;
        U32 hits=filtered?pick(h,w,k,options,ranked,f):h->count;
        total+=hits;
        list[i]=(Cursor){h,ranked?h->ranked:h->order[mode],0,0,0,ranked?hits:h->count};
        if(hits)advance(list+i,desc,ranked?0:filtered);
    }
    if(path){
        *position=-1;
        for(U32 i=0;i<total;i++){
            Cursor *c=first_hit(list,n,mode,desc,ranked);
            if(!c)break;
            const PdfLab *h=c->h;
            Row row=h->row[c->id];
            Slice d=h->dir[row.dir].s, name=h->name[row.name].s;
            if(d.n+1+name.n==length && path[d.n]=='\\' &&
               !memcmp(h->pool+d.off,path,d.n*sizeof(Ch)) &&
               !memcmp(h->pool+name.off,path+d.n+1,name.n*sizeof(Ch))){
                *position=(int32_t)i;
                break;
            }
            advance(c,desc,ranked?0:filtered);
        }
        return NULL;
    }
    return render(list,n,mode,desc,ranked?0:filtered,total,offset,limit,bytes,ranked);
}
const Byte *pdf_search(PdfLab **indexes,U32 n,const Ch *packet,size_t units,U32 options,const PdfFilter *f,
                       U32 order,U32 offset,U32 limit,size_t *bytes){
    return search_core(indexes,n,packet,units,options,f,order,offset,limit,bytes,NULL,0,NULL);
}
int32_t pdf_locate(PdfLab **indexes,U32 n,const Ch *packet,size_t units,U32 options,const PdfFilter *f,
                   U32 order,const Ch *path,U32 length){
    int32_t position=-2;
    size_t bytes=0;
    if(path)search_core(indexes,n,packet,units,options,f,order,0,0,&bytes,path,length,&position);
    return position;
}

/* Project the same positive matches back to UTF-16 on one visible row. No index,
 * path, query, callback or result pointer is retained by this operation. */
static void mark_glob(const Ch *p,U32 n,const Ch *q,U32 m,Byte *dest,Byte *tmp){
    memset(tmp,0,n);
    if(trace_glob(p,n,q,m,tmp))for(U32 i=0;i<n;i++)dest[i]|=tmp[i];
}
static void mark_text(const PdfLab *h,Slice s,const Extra *e,const Word *w,U32 value,U32 fuzzy,Byte *dest,Byte *tmp){
    const Ch *p=h->pool+s.off;
    const Term *t=&w->raw;
    if(w->flags&WILD){
        mark_glob(p,wildcard_units(p,s.n,t->p,t->n,w->extension),t->p,t->n,dest,tmp);
        return;
    }
    int phonetic=value==PHONETIC;
    if(!phonetic && value!=FOLDED && value!=LONG_FOLDED){
        for(U32 i=0;i+t->n<=s.n;i++)if(same(p+i,t->p,t->n))memset(dest+i,1,t->n);
        return;
    }
    t=&w->flat;
    U32 units=phonetic?(fuzzy?e->shortened:e->phonetic):e->len;
    const Byte *a=(fuzzy?h->joined:h->phon)+s.off;
    memset(tmp,0,units);
    for(U32 i=0;i+t->n<=units;i++){
        if(phonetic){
            U32 j=0;
            while(j<t->n && a[i+j]==t->p[j])j++;
            if(j<t->n)continue;
        }else if(!same(h->compact+s.off+i,t->p,t->n))continue;
        memset(tmp+i,1,t->n);
    }
    for(U32 i=0,k=0;i<s.n && k<units;){
        U32 width=phonetic?scalar_width(p+i,s.n-i):1;
        if(!fuzzy || !delimiter(p[i])){
            if(tmp[k])memset(dest+i,1,width);
            k++;
        }
        i+=width;
    }
}
static void mark_path(const PdfLab *h,Slice dir,Slice leaf,const Word *w,Byte *mask,Byte *tmp){
    if(w->flags&LEAF)return;
    const Term *t=&w->raw;
    const Ch *p=h->pool;
    int at=folder_at(p,dir.n,w);
    if(w->flags&WILD){
        if(at<0 || !t->slash)return;
        U32 size=t->n-t->slash;
        const Ch *q=t->p+t->slash;
        if(size && !wildcard(p+leaf.off,leaf.n,q,size,w->extension))return;
        mark_glob(p+at,dir.n-(U32)at,t->p,t->slash-1,mask+at,tmp);
        if(size)mark_glob(p+leaf.off,wildcard_units(p+leaf.off,leaf.n,q,size,w->extension),q,size,mask+leaf.off,tmp);
    }else if(at>=0){
        memset(mask+at,1,t->n-(t->p[t->n-1]=='\\'?1u:0u));
    }else if(t->slash && (!(w->flags&DRIVE)||t->slash==dir.n+1) && crosses(h,dir,leaf,t)){
        memset(mask+leaf.off-t->slash,1,t->n);
    }
}
int pdf_highlight(const Ch *packet,size_t units,U32 fuzzy,const Ch *path,U32 folder,U32 name,
                  PdfInitials project,Byte *work,size_t bytes){
    if(!packet || !units || units>MAX_QUERY+2*MAX_TERM_COUNT || fuzzy>1 || !path ||
        folder<2 || folder>32767 || !name || name>255 || path[folder]!='\\' ||
        !project || !work || ((uintptr_t)work&1))return 0;
    U32 n=folder+1+name;
    if(bytes<6ull*n)return 0;
    Ch raw[MAX_QUERY],flat[MAX_QUERY];Word terms_[MAX_TERM_COUNT];U32 k;
    if(!decode(packet,units,raw,flat,terms_,&k,fuzzy))return 0;
    PdfLab h={0};
    h.pool=(Ch*)path;h.compact=(Ch*)work;h.phon=work+2*n;h.joined=work+3*n;
    Byte *mask=work+4*n,*tmp=work+5*n;
    memset(mask,0,n);
    Slice dir={0,folder},leaf={folder+1,name};
    Extra d={0},f={0};
    int haveLeaf=0,haveDir=0;
    for(U32 j=0;j<k;j++){
        const Word *w=terms_+j;
        if(w->flags&NEG)continue;
        if(w->flags&PATH){mark_path(&h,dir,leaf,w,mask,tmp);continue;}
        if(!haveLeaf){if(!enrich(&h,&f,leaf,1,project))return 0;haveLeaf=1;}
        U32 hit=evaluate(&h,leaf,&f,w,1,fuzzy);
        if(hit)mark_text(&h,leaf,&f,w,hit,fuzzy,mask+leaf.off,tmp);
        else if(!(w->flags&(LEAF|WILD))){
            if(!haveDir){if(!enrich(&h,&d,dir,0,project))return 0;haveDir=1;}
            hit=evaluate(&h,dir,&d,w,0,fuzzy);
            if(hit)mark_text(&h,dir,&d,w,hit,fuzzy,mask,tmp);
        }
    }
    return 1;
}
