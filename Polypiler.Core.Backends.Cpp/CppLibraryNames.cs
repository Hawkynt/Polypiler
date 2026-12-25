using System;
using System.Collections.Generic;

namespace Polypiler.Core.Backends.Cpp;

/// <summary>
/// The lower-case names the C and POSIX libraries have in the global namespace: functions, types, structures,
/// objects, enumerators and macros. A namespace of such a name does not compile beside the header that declares it (#3265).
/// </summary>
/// <remarks>
/// The system interfaces of POSIX.1-2024 (IEEE Std 1003.1-2024, its index of functions, which contains those of ISO C)
/// and what the standard headers of g++ 16.2.1 with glibc 2.44 and the headers of POSIX declare in the global
/// namespace. The names of GNU are among them, because g++ always defines <c>_GNU_SOURCE</c>.
/// </remarks>
internal static class CppLibraryNames {

  /// <summary>The endings of the variants of the mathematical functions for the interchange types of ISO C23, annex H.</summary>
  private static readonly string[] _interchangeTypes = ["f32x", "f64x", "f32", "f64", "f128"];

  /// <summary>Whether the library has <paramref name="name"/>, or it is the variant for an interchange type of a name the library has: <c>sinf32</c>, <c>lgammaf32_r</c>.</summary>
  public static bool Contains(string name) {
    if (_names.Contains(name))
      return true;

    const string reentrant = "_r";
    var ending = name.EndsWith(reentrant, StringComparison.Ordinal) ? reentrant : "";
    var stem = name[..^ending.Length];
    foreach (var type in _interchangeTypes)
      if (stem.EndsWith(type, StringComparison.Ordinal) && _names.Contains(stem[..^type.Length] + ending))
        return true;

    return false;
  }

  private static readonly HashSet<string> _names = new("""
    a64l abort abs accept accept4 access acct acos acosf acosh acoshf acoshl acosl acospi acospif acospil active_reg_t
    addrinfo adjtime aio_cancel aio_error aio_fsync aio_read aio_return aio_suspend aio_write aiocb alarm
    aligned_alloc alloca alphasort arc4random arc4random_buf arc4random_uniform asctime asctime_r asin asinf asinh
    asinhf asinhl asinl asinpi asinpif asinpil asprintf assert at_quick_exit atan atan2 atan2f atan2l atan2pi atan2pif
    atan2pil atanf atanh atanhf atanhl atanl atanpi atanpif atanpil atexit atof atoi atol atoll atomic_bool
    atomic_char atomic_char16_t atomic_char32_t atomic_char8_t atomic_compare_exchange_strong
    atomic_compare_exchange_strong_explicit atomic_compare_exchange_weak atomic_compare_exchange_weak_explicit
    atomic_exchange atomic_exchange_explicit atomic_fetch_add atomic_fetch_add_explicit atomic_fetch_and
    atomic_fetch_and_explicit atomic_fetch_or atomic_fetch_or_explicit atomic_fetch_sub atomic_fetch_sub_explicit
    atomic_fetch_xor atomic_fetch_xor_explicit atomic_flag atomic_flag_clear atomic_flag_clear_explicit
    atomic_flag_test_and_set atomic_flag_test_and_set_explicit atomic_init atomic_int atomic_int16_t atomic_int32_t
    atomic_int64_t atomic_int8_t atomic_int_fast16_t atomic_int_fast32_t atomic_int_fast64_t atomic_int_fast8_t
    atomic_int_least16_t atomic_int_least32_t atomic_int_least64_t atomic_int_least8_t atomic_intmax_t atomic_intptr_t
    atomic_is_lock_free atomic_llong atomic_load atomic_load_explicit atomic_long atomic_ptrdiff_t atomic_schar
    atomic_short atomic_signal_fence atomic_size_t atomic_store atomic_store_explicit atomic_thread_fence atomic_uchar
    atomic_uint atomic_uint16_t atomic_uint32_t atomic_uint64_t atomic_uint8_t atomic_uint_fast16_t
    atomic_uint_fast32_t atomic_uint_fast64_t atomic_uint_fast8_t atomic_uint_least16_t atomic_uint_least32_t
    atomic_uint_least64_t atomic_uint_least8_t atomic_uintmax_t atomic_uintptr_t atomic_ullong atomic_ulong
    atomic_ushort atomic_wchar_t basename bcmp bcopy be16toh be32toh be64toh bind bind_textdomain_codeset
    bindtextdomain blkcnt64_t blkcnt_t blksize_t brk bsearch btowc bzero c16rtomb c32rtomb c8rtomb cabs cabsf cabsl
    cacos cacosf cacosh cacoshf cacoshl cacosl caddr_t call_once calloc canonicalize canonicalize_file_name
    canonicalizef canonicalizel carg cargf cargl casin casinf casinh casinhf casinhl casinl catan catanf catanh
    catanhf catanhl catanl catclose catgets catopen cbrt cbrtf cbrtl cc_t ccos ccosf ccosh ccoshf ccoshl ccosl ceil
    ceilf ceill cexp cexpf cexpl cfgetispeed cfgetospeed cfsetispeed cfsetospeed chdir chmod chown chroot cimag cimagf
    cimagl clearenv clearerr clearerr_unlocked clock clock_adjtime clock_getcpuclockid clock_getres clock_gettime
    clock_nanosleep clock_settime clock_t clockid_t clog clogf clogl clone close close_range close_range_flags
    closedir closefrom closelog cmsghdr cnd_broadcast cnd_destroy cnd_init cnd_signal cnd_t cnd_timedwait cnd_wait
    comparison_fn_t compoundn compoundnf compoundnl confstr conj conjf conjl connect cookie_close_function_t
    cookie_io_functions_t cookie_read_function_t cookie_seek_function_t cookie_write_function_t copy_file_range
    copysign copysignf copysignl cos cosf cosh coshf coshl cosl cospi cospif cospil cpow cpowf cpowl cproj cprojf
    cprojl cpu_set_t creal crealf creall creat crypt csin csinf csinh csinhf csinhl csinl csqrt csqrtf csqrtl ctan
    ctanf ctanh ctanhf ctanhl ctanl ctermid ctime ctime_r cuserid daddl daddr_t daemon datum daylight dbm_clearerr
    dbm_close dbm_delete dbm_dirfno dbm_error dbm_fetch dbm_firstkey dbm_nextkey dbm_open dbm_pagfno dbm_rdonly
    dbm_store dcgettext dcgettext_l dcngettext dcngettext_l ddivl dev_t dfmal dgettext dgettext_l difftime dirent
    dirfd dirname div div_t dladdr dlclose dlerror dlopen dlsym dmull dngettext dngettext_l double_t dprintf drand48
    drand48_data drand48_r drem dremf dreml dsqrtl dsubl dup dup2 dup3 duplocale dysize eaccess ecvt ecvt_r encrypt
    endgrent endhostent endnetent endorder endprotoent endpwent endservent endusershell endutxent entry environ
    erand48 erand48_r erf erfc erfcf erfcl erff erfl error_t euidaccess execl execle execlp execv execve execveat
    execvp execvpe exit exp exp10 exp10f exp10l exp10m1 exp10m1f exp10m1l exp2 exp2f exp2l exp2m1 exp2m1f exp2m1l expf
    expl explicit_bzero expm1 expm1f expm1l f32addf128 f32addf32x f32addf64 f32addf64x f32divf128 f32divf32x f32divf64
    f32divf64x f32fmaf128 f32fmaf32x f32fmaf64 f32fmaf64x f32mulf128 f32mulf32x f32mulf64 f32mulf64x f32sqrtf128
    f32sqrtf32x f32sqrtf64 f32sqrtf64x f32subf128 f32subf32x f32subf64 f32subf64x f32xaddf128 f32xaddf64 f32xaddf64x
    f32xdivf128 f32xdivf64 f32xdivf64x f32xfmaf128 f32xfmaf64 f32xfmaf64x f32xmulf128 f32xmulf64 f32xmulf64x
    f32xsqrtf128 f32xsqrtf64 f32xsqrtf64x f32xsubf128 f32xsubf64 f32xsubf64x f64addf128 f64addf64x f64divf128
    f64divf64x f64fmaf128 f64fmaf64x f64mulf128 f64mulf64x f64sqrtf128 f64sqrtf64x f64subf128 f64subf64x f64xaddf128
    f64xdivf128 f64xfmaf128 f64xmulf128 f64xsqrtf128 f64xsubf128 fabs fabsf fabsl faccessat fadd faddl fchdir fchmod
    fchmodat fchown fchownat fclose fcloseall fcntl fcvt fcvt_r fd_mask fd_set fdatasync fdim fdimf fdiml fdiv fdivl
    fdopen fdopendir feclearexcept fedisableexcept feenableexcept fegetenv fegetexcept fegetexceptflag fegetmode
    fegetround feholdexcept femode_t fenv_t feof feof_unlocked feraiseexcept ferror ferror_unlocked fesetenv
    fesetexcept fesetexceptflag fesetmode fesetround fetestexcept fetestexceptflag feupdateenv fexcept_t fexecve
    fflush fflush_unlocked ffma ffmal ffs ffsl ffsll fgetc fgetc_unlocked fgetpos fgetpos64 fgets fgets_unlocked
    fgetwc fgetwc_unlocked fgetws fgetws_unlocked fileno fileno_unlocked finite finitef finitel float_t flock
    flockfile floor floorf floorl fma fmaf fmal fmax fmaxf fmaximum fmaximum_mag fmaximum_mag_num fmaximum_mag_numf
    fmaximum_mag_numl fmaximum_magf fmaximum_magl fmaximum_num fmaximum_numf fmaximum_numl fmaximumf fmaximuml fmaxl
    fmaxmag fmaxmagf fmaxmagl fmemopen fmin fminf fminimum fminimum_mag fminimum_mag_num fminimum_mag_numf
    fminimum_mag_numl fminimum_magf fminimum_magl fminimum_num fminimum_numf fminimum_numl fminimumf fminimuml fminl
    fminmag fminmagf fminmagl fmod fmodf fmodl fmtmsg fmul fmull fnmatch fopen fopen64 fopencookie fork fpathconf
    fpclassify fpos64_t fpos_t fpregset_t fprintf fputc fputc_unlocked fputs fputs_unlocked fputwc fputwc_unlocked
    fputws fputws_unlocked fread fread_unlocked free free_aligned_sized free_sized freeaddrinfo freelocale freopen
    freopen64 frexp frexpf frexpl fromfp fromfpf fromfpl fromfpx fromfpxf fromfpxl fsblkcnt64_t fsblkcnt_t fscanf
    fseek fseeko fseeko64 fsetpos fsetpos64 fsfilcnt64_t fsfilcnt_t fsid_t fsqrt fsqrtl fstat fstatat fstatvfs fsub
    fsubl fsync ftell ftello ftello64 ftok ftruncate ftruncate64 ftrylockfile ftw funlockfile futimens futimes
    futimesat fwide fwprintf fwrite fwrite_unlocked fwscanf gai_strerror gamma gammaf gammal gcvt get_current_dir_name
    getaddrinfo getc getc_unlocked getchar getchar_unlocked getcpu getcwd getdate getdate_err getdate_r getdelim
    getdomainname getdtablesize getegid getentropy getenv geteuid getgid getgrent getgrgid getgrgid_r getgrnam
    getgrnam_r getgroups gethostbyaddr gethostbyname gethostent gethostid gethostname getitimer getline getloadavg
    getlocalename_l getlogin getlogin_r getnameinfo getnetbyaddr getnetbyname getnetent getopt getpagesize getpass
    getpayload getpayloadf getpayloadl getpeername getpgid getpgrp getpid getppid getpriority getprotobyname
    getprotobynumber getprotoent getpt getpwent getpwnam getpwnam_r getpwuid getpwuid_r getresgid getresuid getrlimit
    getrusage getservbyname getservbyport getservent getsid getsockname getsockopt getsubopt gettext gettext_l gettid
    gettimeofday getuid getusershell getutxent getutxid getutxline getw getwc getwc_unlocked getwchar
    getwchar_unlocked getwd gid_t glob glob_t globfree gmtime gmtime_r grantpt greg_t gregset_t group group_member
    gsignal hcreate hdestroy hostent hsearch htobe16 htobe32 htobe64 htole16 htole32 htole64 htonl htons hypot hypotf
    hypotl iconv iconv_close iconv_open iconv_t id_t idtype_t if_freenameindex if_indextoname if_nameindex
    if_nametoindex ilogb ilogbf ilogbl imaxabs imaxdiv imaxdiv_t in6_addr in6addr_any in6addr_loopback in_addr
    in_addr_t in_port_t index inet_addr inet_lnaof inet_makeaddr inet_netof inet_network inet_ntoa inet_ntop inet_pton
    initstate initstate_r ino64_t ino_t insque int16_t int32_t int64_t int8_t int_fast16_t int_fast32_t int_fast64_t
    int_fast8_t int_least16_t int_least32_t int_least64_t int_least8_t intmax_t intptr_t iovec ipc_perm ipv6_mreq
    isalnum isalnum_l isalpha isalpha_l isascii isatty isblank isblank_l iscanonical iscntrl iscntrl_l isctype isdigit
    isdigit_l iseqsig isfinite isgraph isgraph_l isgreater isgreaterequal isinf isinff isinfl isless islessequal
    islessgreater islower islower_l isnan isnanf isnanl isnormal isprint isprint_l ispunct ispunct_l issignaling
    isspace isspace_l isunordered isupper isupper_l iswalnum iswalnum_l iswalpha iswalpha_l iswblank iswblank_l
    iswcntrl iswcntrl_l iswctype iswctype_l iswdigit iswdigit_l iswgraph iswgraph_l iswlower iswlower_l iswprint
    iswprint_l iswpunct iswpunct_l iswspace iswspace_l iswupper iswupper_l iswxdigit iswxdigit_l isxdigit isxdigit_l
    iszero itimerspec itimerval j0 j0f j0l j1 j1f j1l jmp_buf jn jnf jnl jrand48 jrand48_r key_t kill kill_dependency
    killpg l64a labs lchown lcong48 lcong48_r lconv ldexp ldexpf ldexpl ldiv ldiv_t le16toh le32toh le64toh leaf lfind
    lgamma lgamma_r lgammaf lgammaf_r lgammal lgammal_r linger link linkat lio_listio listen llabs lldiv lldiv_t llogb
    llogbf llogbl llrint llrintf llrintl llround llroundf llroundl locale_t localeconv localtime localtime_r lockf
    lockf64 loff_t log log10 log10f log10l log10p1 log10p1f log10p1l log1p log1pf log1pl log2 log2f log2l log2p1
    log2p1f log2p1l logb logbf logbl logf logl logp1 logp1f logp1l long_double_t longjmp lrand48 lrand48_r lrint
    lrintf lrintl lround lroundf lroundl lsearch lseek lseek64 lstat lutimes malloc math_errhandling max_align_t mblen
    mbrlen mbrtoc16 mbrtoc32 mbrtoc8 mbrtowc mbsinit mbsnrtowcs mbsrtowcs mbstate_t mbstowcs mbtowc mcontext_t
    memalignment memccpy memchr memcmp memcpy memfrob memmem memmove memory_order memory_order_acq_rel
    memory_order_acquire memory_order_consume memory_order_relaxed memory_order_release memory_order_seq_cst mempcpy
    memrchr memset memset_explicit mkdir mkdirat mkdtemp mkfifo mkfifoat mknod mknodat mkostemp mkostemp64 mkostemps
    mkostemps64 mkstemp mkstemp64 mkstemps mkstemps64 mktemp mktime mlock mlockall mmap mode_t modf modff modfl
    mprotect mq_attr mq_close mq_getattr mq_notify mq_open mq_receive mq_send mq_setattr mq_timedreceive mq_timedsend
    mq_unlink mqd_t mrand48 mrand48_r msgctl msgget msghdr msglen_t msgqnum_t msgrcv msgsnd msqid_ds msync mtx_destroy
    mtx_init mtx_lock mtx_plain mtx_recursive mtx_t mtx_timed mtx_timedlock mtx_trylock mtx_unlock munlock munlockall
    munmap nan nanf nanl nanosleep nearbyint nearbyintf nearbyintl netent newlocale nextafter nextafterf nextafterl
    nextdown nextdownf nextdownl nexttoward nexttowardf nexttowardl nextup nextupf nextupl nfds_t nftw ngettext
    ngettext_l nice nl_catd nl_item nl_langinfo nl_langinfo_l nlink_t nrand48 nrand48_r ntohl ntohs nullptr_t obstack
    obstack_printf obstack_vprintf off64_t off_t on_exit once_flag open open_memstream open_wmemstream openat opendir
    openlog optarg opterr optind optopt passwd pathconf pause pclose perror pid_t pipe pipe2 poll pollfd popen
    posix_close posix_devctl posix_fadvise posix_fallocate posix_getdents posix_madvise posix_mem_offset
    posix_memalign posix_openpt posix_spawn posix_spawn_file_actions_addchdir posix_spawn_file_actions_addclose
    posix_spawn_file_actions_adddup2 posix_spawn_file_actions_addfchdir posix_spawn_file_actions_addopen
    posix_spawn_file_actions_destroy posix_spawn_file_actions_init posix_spawn_file_actions_t posix_spawnattr_destroy
    posix_spawnattr_getflags posix_spawnattr_getpgroup posix_spawnattr_getschedparam posix_spawnattr_getschedpolicy
    posix_spawnattr_getsigdefault posix_spawnattr_getsigmask posix_spawnattr_init posix_spawnattr_setflags
    posix_spawnattr_setpgroup posix_spawnattr_setschedparam posix_spawnattr_setschedpolicy
    posix_spawnattr_setsigdefault posix_spawnattr_setsigmask posix_spawnattr_t posix_spawnp posix_typed_mem_get_info
    posix_typed_mem_open postorder pow powf powl pown pownf pownl powr powrf powrl ppoll pread pread64 preorder printf
    profil program_invocation_name program_invocation_short_name protoent pselect psiginfo psignal pthread_atfork
    pthread_attr_destroy pthread_attr_getaffinity_np pthread_attr_getdetachstate pthread_attr_getguardsize
    pthread_attr_getinheritsched pthread_attr_getschedparam pthread_attr_getschedpolicy pthread_attr_getscope
    pthread_attr_getsigmask_np pthread_attr_getstack pthread_attr_getstackaddr pthread_attr_getstacksize
    pthread_attr_init pthread_attr_setaffinity_np pthread_attr_setdetachstate pthread_attr_setguardsize
    pthread_attr_setinheritsched pthread_attr_setschedparam pthread_attr_setschedpolicy pthread_attr_setscope
    pthread_attr_setsigmask_np pthread_attr_setstack pthread_attr_setstackaddr pthread_attr_setstacksize
    pthread_attr_t pthread_barrier_destroy pthread_barrier_init pthread_barrier_t pthread_barrier_wait
    pthread_barrierattr_destroy pthread_barrierattr_getpshared pthread_barrierattr_init pthread_barrierattr_setpshared
    pthread_barrierattr_t pthread_cancel pthread_cleanup_pop pthread_cleanup_push pthread_clockjoin_np
    pthread_cond_broadcast pthread_cond_clockwait pthread_cond_destroy pthread_cond_init pthread_cond_signal
    pthread_cond_t pthread_cond_timedwait pthread_cond_wait pthread_condattr_destroy pthread_condattr_getclock
    pthread_condattr_getpshared pthread_condattr_init pthread_condattr_setclock pthread_condattr_setpshared
    pthread_condattr_t pthread_create pthread_detach pthread_equal pthread_exit pthread_getaffinity_np
    pthread_getattr_default_np pthread_getattr_np pthread_getconcurrency pthread_getcpuclockid pthread_getname_np
    pthread_getschedparam pthread_getspecific pthread_gettid_np pthread_join pthread_key_create pthread_key_delete
    pthread_key_t pthread_kill pthread_mutex_clocklock pthread_mutex_consistent pthread_mutex_consistent_np
    pthread_mutex_destroy pthread_mutex_getprioceiling pthread_mutex_init pthread_mutex_lock
    pthread_mutex_setprioceiling pthread_mutex_t pthread_mutex_timedlock pthread_mutex_trylock pthread_mutex_unlock
    pthread_mutexattr_destroy pthread_mutexattr_getprioceiling pthread_mutexattr_getprotocol
    pthread_mutexattr_getpshared pthread_mutexattr_getrobust pthread_mutexattr_getrobust_np pthread_mutexattr_gettype
    pthread_mutexattr_init pthread_mutexattr_setprioceiling pthread_mutexattr_setprotocol pthread_mutexattr_setpshared
    pthread_mutexattr_setrobust pthread_mutexattr_setrobust_np pthread_mutexattr_settype pthread_mutexattr_t
    pthread_once pthread_once_t pthread_rwlock_clockrdlock pthread_rwlock_clockwrlock pthread_rwlock_destroy
    pthread_rwlock_init pthread_rwlock_rdlock pthread_rwlock_t pthread_rwlock_timedrdlock pthread_rwlock_timedwrlock
    pthread_rwlock_tryrdlock pthread_rwlock_trywrlock pthread_rwlock_unlock pthread_rwlock_wrlock
    pthread_rwlockattr_destroy pthread_rwlockattr_getkind_np pthread_rwlockattr_getpshared pthread_rwlockattr_init
    pthread_rwlockattr_setkind_np pthread_rwlockattr_setpshared pthread_rwlockattr_t pthread_self
    pthread_setaffinity_np pthread_setattr_default_np pthread_setcancelstate pthread_setcanceltype
    pthread_setconcurrency pthread_setname_np pthread_setschedparam pthread_setschedprio pthread_setspecific
    pthread_sigmask pthread_sigqueue pthread_spin_destroy pthread_spin_init pthread_spin_lock pthread_spin_trylock
    pthread_spin_unlock pthread_spinlock_t pthread_t pthread_testcancel pthread_timedjoin_np pthread_tryjoin_np
    pthread_yield ptrdiff_t ptsname ptsname_r putc putc_unlocked putchar putchar_unlocked putenv puts pututxline putw
    putwc putwc_unlocked putwchar putwchar_unlocked pwrite pwrite64 qecvt qecvt_r qfcvt qfcvt_r qgcvt qsort qsort_r
    quad_t quick_exit raise rand rand_r random random_data random_r rawmemchr re_pattern_buffer re_syntax_options read
    readdir readdir_r readlink readlinkat readv realloc reallocarray realpath recv recvfrom recvmsg reg_errcode_t
    reg_syntax_t regcomp regerror regex_t regexec regfree register_t regmatch_t regoff_t remainder remainderf
    remainderl remove remque remquo remquof remquol rename renameat renameat2 revoke rewind rewinddir rindex rint
    rintf rintl rlim_t rlimit rmdir rootn rootnf rootnl round roundeven roundevenf roundevenl roundf roundl rpmatch
    rsqrt rsqrtf rsqrtl rusage s_reg_t sa_family_t sa_handler sa_sigaction sbrk scalb scalbf scalbl scalbln scalblnf
    scalblnl scalbn scalbnf scalbnl scandir scanf sched_attr sched_get_priority_max sched_get_priority_min
    sched_getaffinity sched_getattr sched_getcpu sched_getparam sched_getscheduler sched_param sched_rr_get_interval
    sched_setaffinity sched_setattr sched_setparam sched_setscheduler sched_yield secure_getenv seed48 seed48_r
    seekdir select sem_clockwait sem_close sem_destroy sem_getvalue sem_init sem_open sem_post sem_t sem_timedwait
    sem_trywait sem_unlink sem_wait sembuf semctl semget semid_ds semop send sendmsg sendto servent setbuf setbuffer
    setdomainname setegid setenv seteuid setgid setgrent sethostent sethostid sethostname setitimer setjmp setkey
    setlinebuf setlocale setlogin setlogmask setnetent setns setpayload setpayloadf setpayloadl setpayloadsig
    setpayloadsigf setpayloadsigl setpgid setpgrp setpriority setprotoent setpwent setregid setresgid setresuid
    setreuid setrlimit setservent setsid setsockopt setstate setstate_r settimeofday setuid setusershell setutxent
    setvbuf shm_open shm_unlink shmat shmatt_t shmctl shmdt shmget shmid_ds shutdown si_addr si_addr_lsb si_arch
    si_band si_call_addr si_fd si_int si_lower si_overrun si_pid si_pkey si_ptr si_status si_stime si_syscall
    si_timerid si_uid si_upper si_utime si_value sig2str sig_atomic_t sig_t sigabbrev_np sigaction sigaddset
    sigaltstack sigandset sigblock sigcontext sigdelset sigdescr_np sigemptyset sigev_notify_attributes
    sigev_notify_function sigevent sigevent_t sigfillset siggetmask sighandler_t sighold sigignore siginfo_t
    siginterrupt sigisemptyset sigismember sigjmp_buf siglongjmp signal signbit signgam significand significandf
    significandl sigorset sigpause sigpending sigprocmask sigqueue sigrelse sigreturn sigset sigset_t sigsetjmp
    sigsetmask sigstack sigsuspend sigtimedwait sigval sigval_t sigwait sigwaitinfo sin sincos sincosf sincosl sinf
    sinh sinhf sinhl sinl sinpi sinpif sinpil size_t sleep snprintf sockaddr sockaddr_in sockaddr_in6 sockaddr_storage
    sockaddr_un sockatmark socket socketpair socklen_t speed_t sprintf sqrt sqrtf sqrtl srand srand48 srand48_r
    srandom srandom_r sscanf ssignal ssize_t stack_t stat statvfs stderr stdin stdout stpcpy stpncpy str2sig
    strcasecmp strcasecmp_l strcasestr strcat strchr strchrnul strcmp strcoll strcoll_l strcpy strcspn strdup strerror
    strerror_l strerror_r strerrordesc_np strerrorname_np strfmon strfmon_l strfromd strfromf strfromf128 strfromf32
    strfromf32x strfromf64 strfromf64x strfroml strfry strftime strftime_l strlcat strlcpy strlen strncasecmp
    strncasecmp_l strncat strncmp strncpy strndup strnlen strpbrk strptime strptime_l strrchr strsep strsignal strspn
    strstr strtod strtod_l strtof strtof128 strtof128_l strtof32 strtof32_l strtof32x strtof32x_l strtof64 strtof64_l
    strtof64x strtof64x_l strtof_l strtoimax strtok strtok_r strtol strtol_l strtold strtold_l strtoll strtoll_l
    strtoq strtoul strtoul_l strtoull strtoull_l strtoumax strtouq strverscmp strxfrm strxfrm_l suseconds_t swab
    swprintf swscanf symlink symlinkat sync syncfs syscall sysconf syslog system sysv_signal tan tanf tanh tanhf tanhl
    tanl tanpi tanpif tanpil tcdrain tcflag_t tcflow tcflush tcgetattr tcgetpgrp tcgetsid tcgetwinsize tcsendbreak
    tcsetattr tcsetpgrp tcsetwinsize tdelete telldir tempnam termios textdomain tfind tgamma tgammaf tgammal tgkill
    thrd_busy thrd_create thrd_current thrd_detach thrd_equal thrd_error thrd_exit thrd_join thrd_nomem thrd_sleep
    thrd_start_t thrd_success thrd_t thrd_timedout thrd_yield time time_t timegm timelocal timer_create timer_delete
    timer_getoverrun timer_gettime timer_settime timer_t times timespec timespec_get timespec_getres timeval timex
    timezone tm tmpfile tmpfile64 tmpnam tmpnam_r tms toascii tolower tolower_l totalorder totalorderf totalorderl
    totalordermag totalordermagf totalordermagl toupper toupper_l towctrans towctrans_l towlower towlower_l towupper
    towupper_l trunc truncate truncate64 truncf truncl tsearch tss_create tss_delete tss_dtor_t tss_get tss_set tss_t
    ttyname ttyname_r ttyslot twalk tzname tzset u_char u_int u_int16_t u_int32_t u_int64_t u_int8_t u_long u_quad_t
    u_short uabs ualarm ucontext_t ufromfp ufromfpf ufromfpl ufromfpx ufromfpxf ufromfpxl uid_t uint uint16_t uint32_t
    uint64_t uint8_t uint_fast16_t uint_fast32_t uint_fast64_t uint_fast8_t uint_least16_t uint_least32_t
    uint_least64_t uint_least8_t uintmax_t uintptr_t ulabs ullabs ulong umask umaxabs uname ungetc ungetwc unlink
    unlinkat unlockpt unsetenv unshare useconds_t uselocale ushort usleep utimensat utimes utmpx utsname va_arg
    va_copy va_end va_list va_start valloc vasprintf vdprintf vfork vfprintf vfscanf vfwprintf vfwscanf vhangup
    vprintf vscanf vsnprintf vsprintf vsscanf vswprintf vswscanf vwprintf vwscanf wait waitid waitpid wcpcpy wcpncpy
    wcrtomb wcscasecmp wcscasecmp_l wcscat wcschr wcschrnul wcscmp wcscoll wcscoll_l wcscpy wcscspn wcsdup wcsftime
    wcsftime_l wcslcat wcslcpy wcslen wcsncasecmp wcsncasecmp_l wcsncat wcsncmp wcsncpy wcsnlen wcsnrtombs wcspbrk
    wcsrchr wcsrtombs wcsspn wcsstr wcstod wcstod_l wcstof wcstof128 wcstof128_l wcstof32 wcstof32_l wcstof32x
    wcstof32x_l wcstof64 wcstof64_l wcstof64x wcstof64x_l wcstof_l wcstoimax wcstok wcstol wcstol_l wcstold wcstold_l
    wcstoll wcstoll_l wcstombs wcstoq wcstoul wcstoul_l wcstoull wcstoull_l wcstoumax wcstouq wcswcs wcswidth wcsxfrm
    wcsxfrm_l wctob wctomb wctrans wctrans_l wctrans_t wctype wctype_l wctype_t wcwidth wint_t wmemchr wmemcmp wmemcpy
    wmemmove wmempcpy wmemset wordexp wordexp_t wordfree wprintf write writev wscanf y0 y0f y0l y1 y1f y1l yn ynf ynl
    """.Split([' ', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries), StringComparer.Ordinal);

}
