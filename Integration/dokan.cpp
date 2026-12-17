// Read-only Dokan 2 adapter. Headers are build inputs, not redistributed DLLs.
// The OS path received by a callback is ONLY a lookup key into a fixed list.
// In particular, it is never appended to a disk path.
#define NOMINMAX
#include <dokan.h>
#include <cstdint>
#include <new>
#include <cwchar>

namespace {
struct Asset {
    const wchar_t* name;
    uint64_t size;
    uint64_t stamp;
    uint32_t parent;
    uint32_t dir;
};
using ReadRange = int (*)(const void*, uint32_t, uint64_t, void*, uint32_t);
struct Session {
    const Asset* items;
    uint32_t count;
    const void* owner;
    ReadRange range;
    DOKAN_OPTIONS options;
    DOKAN_OPERATIONS operations;
    DOKAN_HANDLE handle;
    HMODULE module;
    decltype(&DokanInit) init;
    decltype(&DokanShutdown) shutdown;
    decltype(&DokanCreateFileSystem) create;
    decltype(&DokanCloseHandle) close;
    decltype(&DokanDriverVersion) driver;
    decltype(&DokanVersion) version;
    bool started;
    ~Session() {
        if (handle) close(handle);
        if (started) shutdown();
        if (module) FreeLibrary(module);
    }
    int load() {
        // Only accept the system runtime installed by the official installer.
        module=LoadLibraryExW(L"dokan2.dll",nullptr,LOAD_LIBRARY_SEARCH_SYSTEM32);
        if(!module) return 10;
#define VS_DOKAN(field,symbol) \
        field=reinterpret_cast<decltype(field)>(GetProcAddress(module,#symbol)); if(!field) return 11
        VS_DOKAN(init,DokanInit);
        VS_DOKAN(shutdown,DokanShutdown);
        VS_DOKAN(create,DokanCreateFileSystem);
        VS_DOKAN(close,DokanCloseHandle);
        VS_DOKAN(driver,DokanDriverVersion);
        VS_DOKAN(version,DokanVersion);
#undef VS_DOKAN
        init(); started=true;
        const auto api=version();
        if(api<200||api>=300||driver()<200) return 12;
        options.Version=static_cast<USHORT>(api>DOKAN_VERSION?DOKAN_VERSION:api);
        return 0;
    }
};
Session& host(PDOKAN_FILE_INFO info) {
    return *reinterpret_cast<Session*>(info->DokanOptions->GlobalContext);
}
uint32_t lookup(const Session& s, LPCWSTR path) {
    if(!path) return s.count;
    if(path[0]==0) return 0;
    for(uint32_t n=0;n<s.count;++n)
        if(CSTR_EQUAL==CompareStringOrdinal(s.items[n].name,-1,path,-1,TRUE)) return n;
    return s.count;
}
uint32_t index_of(const Session& s,LPCWSTR path,PDOKAN_FILE_INFO info) {
    if(info->Context&&info->Context<=s.count) return static_cast<uint32_t>(info->Context-1);
    return lookup(s,path);
}
NTSTATUS DOKAN_CALLBACK open_asset(LPCWSTR path,PDOKAN_IO_SECURITY_CONTEXT,ACCESS_MASK access,
    ULONG,ULONG,ULONG disposition,ULONG opts,PDOKAN_FILE_INFO info) {
    auto& s=host(info);
    const auto index=lookup(s,path);
    if(index>=s.count) return STATUS_OBJECT_NAME_NOT_FOUND;
    if(disposition==FILE_CREATE) return STATUS_OBJECT_NAME_COLLISION;
    if((disposition!=FILE_OPEN&&disposition!=FILE_OPEN_IF)||(opts&FILE_DELETE_ON_CLOSE)||
        (access&(DELETE|FILE_WRITE_DATA|FILE_APPEND_DATA|FILE_WRITE_ATTRIBUTES|FILE_WRITE_EA|GENERIC_WRITE|WRITE_DAC|WRITE_OWNER)))
        return STATUS_MEDIA_WRITE_PROTECTED;
    const bool dir=s.items[index].dir!=0;
    if(dir&&(opts&FILE_NON_DIRECTORY_FILE)) return STATUS_FILE_IS_A_DIRECTORY;
    if(!dir&&(opts&FILE_DIRECTORY_FILE)) return STATUS_NOT_A_DIRECTORY;
    info->IsDirectory=dir;
    info->Context=index+1;
    return STATUS_SUCCESS;
}
void DOKAN_CALLBACK release_asset(LPCWSTR,PDOKAN_FILE_INFO info) {info->Context=0;}
void DOKAN_CALLBACK cleanup_asset(LPCWSTR,PDOKAN_FILE_INFO) {}
NTSTATUS DOKAN_CALLBACK read_asset(LPCWSTR path,LPVOID dst,DWORD size,LPDWORD actual,LONGLONG pos,PDOKAN_FILE_INFO info) {
    *actual=0;
    auto& s=host(info);
    auto i=index_of(s,path,info);
    if(i>=s.count) return STATUS_OBJECT_NAME_NOT_FOUND;
    const auto& file=s.items[i];
    if(file.dir) return STATUS_FILE_IS_A_DIRECTORY;
    if(pos<0) return STATUS_INVALID_PARAMETER;
    const auto at=static_cast<uint64_t>(pos);
    if(!size||at>=file.size) return STATUS_SUCCESS;
    if(file.size-at<size) size=static_cast<DWORD>(file.size-at);
    if(!dst||!s.range(s.owner,i,at,dst,size))return STATUS_IO_DEVICE_ERROR;
    *actual=size;
    return STATUS_SUCCESS;
}
template<class T> void metadata(const Asset& f,T* out){
    out->dwFileAttributes=f.dir?FILE_ATTRIBUTE_DIRECTORY:FILE_ATTRIBUTE_READONLY;
    out->ftLastWriteTime={static_cast<DWORD>(f.stamp),static_cast<DWORD>(f.stamp>>32)};
    out->ftCreationTime=out->ftLastAccessTime=out->ftLastWriteTime;
    out->nFileSizeHigh=static_cast<DWORD>(f.size>>32);
    out->nFileSizeLow=static_cast<DWORD>(f.size);
}
NTSTATUS DOKAN_CALLBACK describe(LPCWSTR path,LPBY_HANDLE_FILE_INFORMATION out,PDOKAN_FILE_INFO info) {
    const auto& s=host(info);
    auto i=index_of(s,path,info);
    if(i>=s.count) return STATUS_OBJECT_NAME_NOT_FOUND;
    *out={};metadata(s.items[i],out);
    out->nNumberOfLinks=1;
    out->nFileIndexLow=i+1;
    out->dwVolumeSerialNumber=0x56534C31;
    return STATUS_SUCCESS;
}
NTSTATUS DOKAN_CALLBACK list(LPCWSTR path,PFillFindData fill,PDOKAN_FILE_INFO info) {
    const auto& s=host(info);
    auto dir=index_of(s,path,info);
    if(dir>=s.count) return STATUS_OBJECT_PATH_NOT_FOUND;
    if(!s.items[dir].dir)return STATUS_NOT_A_DIRECTORY;
    WIN32_FIND_DATAW data{};
    if(dir){
        metadata(s.items[dir],&data);
        wcscpy_s(data.cFileName,L".");
        if(fill(&data,info)) return STATUS_SUCCESS;
        metadata(s.items[s.items[dir].parent],&data);
        wcscpy_s(data.cFileName,L"..");
        if(fill(&data,info)) return STATUS_SUCCESS;
    }
    for(uint32_t i=1;i<s.count;++i){
        auto& f=s.items[i];
        if(f.parent!=dir)continue;
        data={};metadata(f,&data);
        const auto leaf=wcsrchr(f.name,L'\\');
        if(!leaf||wcslen(leaf+1)>=MAX_PATH)return STATUS_NAME_TOO_LONG;
        wcscpy_s(data.cFileName,leaf+1);
        if(fill(&data,info))break;
    }
    return STATUS_SUCCESS;
}
NTSTATUS DOKAN_CALLBACK space(PULONGLONG available,PULONGLONG total,PULONGLONG freeBytes,PDOKAN_FILE_INFO info){
    const auto& s=host(info);*total=0;
    for(uint32_t i=0;i<s.count;i++)*total+=s.items[i].size;
    *freeBytes=*available=0;return STATUS_SUCCESS;
}
NTSTATUS DOKAN_CALLBACK volume(LPWSTR name,DWORD n,LPDWORD serial,LPDWORD maxComponent,LPDWORD flags,
    LPWSTR fs,DWORD m,PDOKAN_FILE_INFO){
    *serial=0x56534C31;*maxComponent=255;
    *flags=FILE_CASE_PRESERVED_NAMES|FILE_READ_ONLY_VOLUME|FILE_UNICODE_ON_DISK;
    if(n>0)wcsncpy_s(name,n,L"Vinyl Studio",_TRUNCATE);
    if(m>0)wcsncpy_s(fs,m,L"VinylFS",_TRUNCATE);
    return STATUS_SUCCESS;
}
void configure(Session& s,const Asset* items,uint32_t count,const void* user,ReadRange range){
    s.items=items;s.count=count;s.owner=user;s.range=range;
    s.options.Options=DOKAN_OPTION_WRITE_PROTECT|DOKAN_OPTION_CURRENT_SESSION;
    s.options.GlobalContext=reinterpret_cast<ULONG64>(&s);
    s.options.AllocationUnitSize=4096;s.options.SectorSize=512;
    auto& op=s.operations;
    op.ZwCreateFile=open_asset;
    op.Cleanup=cleanup_asset;
    op.CloseFile=release_asset;
    op.ReadFile=read_asset;
    op.GetFileInformation=describe;
    op.FindFiles=list;
    op.GetDiskFreeSpace=space;
    op.GetVolumeInformation=volume;
}
}
extern "C" int vs_driver(){
    Session s{};
    return s.load();
}
extern "C" int vs_mount(const Asset* items,uint32_t count,const void* user,ReadRange read,
    const wchar_t* directory,void** out){
    auto s=new(std::nothrow) Session{};
    if(!s)return 13;
    configure(*s,items,count,user,read);
    int rc=s->load();
    if(rc==0){
        s->options.MountPoint=directory;
        rc=s->create(&s->options,&s->operations,&s->handle);
    }
    if(rc){delete s;return rc;}
    *out=s;return 0;
}
extern "C" void vs_close(void* s){ delete static_cast<Session*>(s); }

#ifdef VS_TESTS
// Identical native callbacks exercised without starting a driver or game.
extern "C" int vs_check(const Asset* items,uint32_t count,const void* user,ReadRange range,
    const wchar_t* file,uint64_t at,void* out,DWORD len){
    Session s{};configure(s,items,count,user,range);
    DOKAN_FILE_INFO f{};f.DokanOptions=&s.options;
    if(open_asset(file,nullptr,GENERIC_WRITE,0,0,FILE_OPEN,0,&f)!=STATUS_MEDIA_WRITE_PROTECTED)return 1;
    if(open_asset(L"\\..\\outside.bin",nullptr,GENERIC_READ,0,0,FILE_OPEN,0,&f)!=STATUS_OBJECT_NAME_NOT_FOUND)return 2;
    if(open_asset(file,nullptr,GENERIC_READ,0,0,FILE_OPEN,0,&f)!=STATUS_SUCCESS)return 3;
    BY_HANDLE_FILE_INFORMATION data{};
    if(describe(file,&data,&f)!=STATUS_SUCCESS||data.nFileIndexLow!=f.Context)return 4;
    DWORD got=0;
    if(read_asset(file,out,len,&got,at,&f)!=STATUS_SUCCESS||got!=len)return 5;
    release_asset(file,&f);
    return 0;
}
#endif
