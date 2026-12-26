// Temporary one-process observation of this repository's candidate on a clean Actions runner.
// DbgHelp owns stack unwinding. Never request a dump, raw memory, arguments, locals or source paths.
#define NOMINMAX
#include <windows.h>
#include <cstdlib>
#include <dbghelp.h>
#include <cstdint>
#include <cstdio>
#include <cstring>
#include <map>
#include <string>
#include <cctype>
#pragma comment(lib,"dbghelp.lib")

static bool Safe(const char* value) {
    if(!value || !*value || strlen(value)>160)return false;
    for(auto p=value;*p;++p) if(!isalnum((unsigned char)*p) && !strchr("_.$:@?~<>-",*p)) return false;
    return true;
}
static void ShowSymbol(HANDLE process,DWORD64 pc) {
    IMAGEHLP_MODULE64 module{};
    module.SizeOfStruct=sizeof(module);
    if(!SymGetModuleInfo64(process,pc,&module) || !Safe(module.ModuleName) ||
        pc<module.BaseOfImage || pc-module.BaseOfImage>=module.ImageSize) return;
    alignas(SYMBOL_INFO) unsigned char bytes[sizeof(SYMBOL_INFO)+MAX_SYM_NAME]{};
    SYMBOL_INFO* sym=reinterpret_cast<SYMBOL_INFO*>(bytes);
    sym->SizeOfStruct=sizeof(SYMBOL_INFO);
    sym->MaxNameLen=MAX_SYM_NAME;
    DWORD64 offset{};
    const bool name=SymFromAddr(process,pc,&offset,sym) && sym->ModBase==module.BaseOfImage && Safe(sym->Name);
    printf("%s+0x%llx",module.ModuleName,pc-module.BaseOfImage);
    if(name)printf(" %s+0x%llx",sym->Name,offset);
    printf("\n");
}
static void ExceptionStack(HANDLE process,HANDLE thread,DWORD code,DWORD64 site) {
    printf("exception 0x%08lx\n",code);
    // Only control flow is requested. No integer, argument, floating-point or debug registers.
    CONTEXT control{};
    control.ContextFlags=CONTEXT_CONTROL;
    if(!GetThreadContext(thread,&control))return;
    SymSetOptions(SYMOPT_DEFERRED_LOADS|SYMOPT_FAIL_CRITICAL_ERRORS|SYMOPT_NO_PROMPTS|SYMOPT_UNDNAME);
    if(!SymInitializeW(process,L".",TRUE))return;
    STACKFRAME64 frame{};
    frame.AddrPC.Mode=frame.AddrStack.Mode=frame.AddrFrame.Mode=AddrModeFlat;
    frame.AddrPC.Offset=control.Rip;
    frame.AddrStack.Offset=frame.AddrFrame.Offset=control.Rsp;
    DWORD64 prev=control.Rip;
    if(site && site!=prev)ShowSymbol(process,site);
    ShowSymbol(process,prev);
    for(int i=0;i<80;i++) {
        if(!StackWalk64(IMAGE_FILE_MACHINE_AMD64,process,thread,&frame,&control,
                         nullptr,SymFunctionTableAccess64,SymGetModuleBase64,nullptr))break;
        if(!frame.AddrPC.Offset)break;
        if(frame.AddrPC.Offset!=prev)ShowSymbol(process,frame.AddrPC.Offset);
        prev=frame.AddrPC.Offset;
        if(!frame.AddrReturn.Offset)break;
    }
    SymCleanup(process);
    fflush(stdout);
}
int wmain() {
    if(!getenv("GITHUB_ACTIONS") || strcmp(getenv("GITHUB_ACTIONS"),"true") ||
       !getenv("ImageOS") || !getenv("CHECKED_HISTORY_DESKTOP"))return 2;
    const auto installed=_wgetenv(L"CHECKED_HISTORY_DESKTOP");
    if(!installed || !std::wstring(installed).ends_with(L"\\Haoduoyu.OriginalUi.exe"))return 2;
    // No attachment to existing processes. Only the verified, newly installed app is started.
    STARTUPINFOW startup{}; startup.cb=sizeof(startup);
    PROCESS_INFORMATION child{};
    if(!CreateProcessW(installed,nullptr,nullptr,nullptr,FALSE,DEBUG_ONLY_THIS_PROCESS,nullptr,nullptr,&startup,&child))return 3;
    std::map<DWORD,HANDLE> own;
    bool initial=true;
    DWORD result=4;
    for(;;){
        DEBUG_EVENT event{};
        if(!WaitForDebugEvent(&event,105000))return 4;
        DWORD status=DBG_CONTINUE;
        switch(event.dwDebugEventCode) {
        case CREATE_PROCESS_DEBUG_EVENT:
            own[event.dwThreadId]=event.u.CreateProcessInfo.hThread;
            if(event.u.CreateProcessInfo.hFile)CloseHandle(event.u.CreateProcessInfo.hFile);
            break;
        case CREATE_THREAD_DEBUG_EVENT:
            own[event.dwThreadId]=event.u.CreateThread.hThread;
            break;
        case EXIT_THREAD_DEBUG_EVENT:
            own.erase(event.dwThreadId);break;
        case LOAD_DLL_DEBUG_EVENT:
            if(event.u.LoadDll.hFile)CloseHandle(event.u.LoadDll.hFile);
            break;
        case EXCEPTION_DEBUG_EVENT:{
            const auto code=event.u.Exception.ExceptionRecord.ExceptionCode;
            if(initial && code==EXCEPTION_BREAKPOINT){initial=false;break;}
            status=DBG_EXCEPTION_NOT_HANDLED;
            if((code==0xe0464645u || code==0xc0000409u || code==0xc0000602u || !event.u.Exception.dwFirstChance)
                && own.count(event.dwThreadId))ExceptionStack(child.hProcess,own.at(event.dwThreadId),code,reinterpret_cast<DWORD64>(event.u.Exception.ExceptionRecord.ExceptionAddress));
            break;
        }
        case EXIT_PROCESS_DEBUG_EVENT:
            result=event.u.ExitProcess.dwExitCode;break;
        }
        if(!ContinueDebugEvent(event.dwProcessId,event.dwThreadId,status))return 5;
        if(event.dwDebugEventCode==EXIT_PROCESS_DEBUG_EVENT)break;
    }
    CloseHandle(child.hThread);
    CloseHandle(child.hProcess);
    return static_cast<int>(result);
}
