#include <assert.h>
#include <ctype.h>
#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>

#ifndef WIN32_LEAN_AND_MEAN
#define WIN32_LEAN_AND_MEAN
#endif
#include <winsock2.h>
#include <windows.h>

#include "compat.h"
#include "dnssd.h"
#include "dnssdint.h"
#include "utils.h"
#include "mdnsd.h"

#define MAX_SERVNAME 256
#define BC_BONJOUR_ERR_NOERROR 0

#if !defined(EFI32) && !defined(EFI64)
#define BC_DNSSD_STDCALL __stdcall
#else
#define BC_DNSSD_STDCALL
#endif

typedef struct _DNSServiceRef_t* bc_DNSServiceRef;
typedef union _bc_TXTRecordRef_t {
    char PrivateData[16];
    char* ForceNaturalAlignment;
} bc_TXTRecordRef;
typedef uint32_t bc_DNSServiceFlags;
typedef int32_t bc_DNSServiceErrorType;

typedef void(BC_DNSSD_STDCALL* bc_DNSServiceRegisterReply)(
    bc_DNSServiceRef sdRef,
    bc_DNSServiceFlags flags,
    bc_DNSServiceErrorType errorCode,
    const char* name,
    const char* regtype,
    const char* domain,
    void* context);

typedef bc_DNSServiceErrorType(BC_DNSSD_STDCALL* bc_DNSServiceRegister_t)(
    bc_DNSServiceRef* sdRef,
    bc_DNSServiceFlags flags,
    uint32_t interfaceIndex,
    const char* name,
    const char* regtype,
    const char* domain,
    const char* host,
    uint16_t port,
    uint16_t txtLen,
    const void* txtRecord,
    bc_DNSServiceRegisterReply callBack,
    void* context);
typedef void(BC_DNSSD_STDCALL* bc_DNSServiceRefDeallocate_t)(bc_DNSServiceRef sdRef);
typedef int(BC_DNSSD_STDCALL* bc_DNSServiceRefSockFD_t)(bc_DNSServiceRef sdRef);
typedef bc_DNSServiceErrorType(BC_DNSSD_STDCALL* bc_DNSServiceProcessResult_t)(bc_DNSServiceRef sdRef);
typedef void(BC_DNSSD_STDCALL* bc_TXTRecordCreate_t)(
    bc_TXTRecordRef* txtRecord,
    uint16_t bufferLen,
    void* buffer);
typedef void(BC_DNSSD_STDCALL* bc_TXTRecordDeallocate_t)(bc_TXTRecordRef* txtRecord);
typedef bc_DNSServiceErrorType(BC_DNSSD_STDCALL* bc_TXTRecordSetValue_t)(
    bc_TXTRecordRef* txtRecord,
    const char* key,
    uint8_t valueSize,
    const void* value);
typedef uint16_t(BC_DNSSD_STDCALL* bc_TXTRecordGetLength_t)(const bc_TXTRecordRef* txtRecord);
typedef const void*(BC_DNSSD_STDCALL* bc_TXTRecordGetBytesPtr_t)(const bc_TXTRecordRef* txtRecord);

typedef enum bc_dnssd_backend_e {
    BACKEND_NONE = 0,
    BACKEND_BONJOUR = 1,
    BACKEND_MDNSD = 2
} bc_dnssd_backend_t;

typedef struct dnssd_private_s {
    bc_dnssd_backend_t backend;

    /* Apple Bonjour dynamic handles */
    HMODULE module;
    bc_DNSServiceRegister_t DNSServiceRegister;
    bc_DNSServiceRefDeallocate_t DNSServiceRefDeallocate;
    bc_DNSServiceRefSockFD_t DNSServiceRefSockFD;
    bc_DNSServiceProcessResult_t DNSServiceProcessResult;
    bc_TXTRecordCreate_t TXTRecordCreate;
    bc_TXTRecordSetValue_t TXTRecordSetValue;
    bc_TXTRecordGetLength_t TXTRecordGetLength;
    bc_TXTRecordGetBytesPtr_t TXTRecordGetBytesPtr;
    bc_TXTRecordDeallocate_t TXTRecordDeallocate;

    bc_TXTRecordRef bonjour_raop_record;
    bc_TXTRecordRef bonjour_airplay_record;
    bc_DNSServiceRef bonjour_raop_service;
    bc_DNSServiceRef bonjour_airplay_service;

    /* Built-in mdnsd fallback state */
    mdnsd_txt_t mdnsd_raop_record;
    mdnsd_txt_t mdnsd_airplay_record;
    char host_name[MDNSD_MAX_NAME];
    char raop_name[MDNSD_MAX_NAME];
    char airplay_name[MDNSD_MAX_NAME];
    unsigned short raop_port;
    unsigned short airplay_port;
    int raop_registered;
    int airplay_registered;
    mdnsd_t* mdnsd;
} dnssd_private_t;

static void BC_DNSSD_STDCALL bc_bonjour_register_cb(
    bc_DNSServiceRef sdRef,
    bc_DNSServiceFlags flags,
    bc_DNSServiceErrorType errorCode,
    const char* name,
    const char* regtype,
    const char* domain,
    void* context)
{
    (void)sdRef;
    (void)flags;
    (void)errorCode;
    (void)name;
    (void)regtype;
    (void)domain;
    (void)context;
}

static void bc_sanitize_label(char* label)
{
    char* dot = strchr(label, '.');
    if (dot) {
        *dot = '\0';
    }
    for (char* ptr = label; *ptr; ++ptr) {
        if (!isalnum((unsigned char)*ptr) && *ptr != '-') {
            *ptr = '-';
        }
    }
}

static void bc_make_host_name(char* dst, size_t dst_len)
{
    char host[128];
    if (gethostname(host, sizeof(host)) || !host[0]) {
        snprintf(host, sizeof(host), "BlankCast");
    }
    host[sizeof(host) - 1] = '\0';
    bc_sanitize_label(host);
    snprintf(dst, dst_len, "%s.local", host);
}

static int bc_prepare_mdnsd_names(dnssd_private_t* priv, dnssd_t* pub)
{
    char hwaddr[2 * MAX_HWADDR_LEN + 1];
    if (utils_hwaddr_raop(hwaddr, sizeof(hwaddr), pub->hw_addr, pub->hw_addr_len) < 0) {
        return -1;
    }
    if (snprintf(priv->raop_name, sizeof(priv->raop_name), "%s@%s._raop._tcp.local",
                 hwaddr, pub->name) >= (int)sizeof(priv->raop_name)) {
        return -1;
    }
    if (snprintf(priv->airplay_name, sizeof(priv->airplay_name), "%s._airplay._tcp.local",
                 pub->name) >= (int)sizeof(priv->airplay_name)) {
        return -1;
    }
    bc_make_host_name(priv->host_name, sizeof(priv->host_name));
    return 0;
}

static int bc_build_mdnsd_raop_txt(dnssd_t* pub)
{
    dnssd_private_t* priv = (dnssd_private_t*)pub->dnssd_private;
    char features[22] = {0};
    const char* pw = "false";
    const char* sf = RAOP_SF;

    switch (pub->pin_pw) {
    case 1:
        pw = "true";
        sf = "0x8c";
        break;
    case 2:
    case 3:
        pw = "true";
        sf = "0x84";
        break;
    default:
        break;
    }

    snprintf(features, sizeof(features), "0x%X,0x%X", pub->features1, pub->features2);
    priv->mdnsd_raop_record.length = 0;

    return mdnsd_txt_add(&priv->mdnsd_raop_record, "ch", RAOP_CH) ||
           mdnsd_txt_add(&priv->mdnsd_raop_record, "cn", RAOP_CN) ||
           mdnsd_txt_add(&priv->mdnsd_raop_record, "da", RAOP_DA) ||
           mdnsd_txt_add(&priv->mdnsd_raop_record, "et", RAOP_ET) ||
           mdnsd_txt_add(&priv->mdnsd_raop_record, "vv", RAOP_VV) ||
           mdnsd_txt_add(&priv->mdnsd_raop_record, "ft", features) ||
           mdnsd_txt_add(&priv->mdnsd_raop_record, "am", GLOBAL_MODEL) ||
           mdnsd_txt_add(&priv->mdnsd_raop_record, "md", RAOP_MD) ||
           mdnsd_txt_add(&priv->mdnsd_raop_record, "rhd", RAOP_RHD) ||
           mdnsd_txt_add(&priv->mdnsd_raop_record, "pw", pw) ||
           mdnsd_txt_add(&priv->mdnsd_raop_record, "sr", RAOP_SR) ||
           mdnsd_txt_add(&priv->mdnsd_raop_record, "ss", RAOP_SS) ||
           mdnsd_txt_add(&priv->mdnsd_raop_record, "sv", RAOP_SV) ||
           mdnsd_txt_add(&priv->mdnsd_raop_record, "tp", RAOP_TP) ||
           mdnsd_txt_add(&priv->mdnsd_raop_record, "txtvers", RAOP_TXTVERS) ||
           mdnsd_txt_add(&priv->mdnsd_raop_record, "sf", sf) ||
           mdnsd_txt_add(&priv->mdnsd_raop_record, "vs", RAOP_VS) ||
           mdnsd_txt_add(&priv->mdnsd_raop_record, "vn", RAOP_VN) ||
           mdnsd_txt_add(&priv->mdnsd_raop_record, "pk", pub->pk ? pub->pk : "");
}

static int bc_build_mdnsd_airplay_txt(dnssd_t* pub)
{
    dnssd_private_t* priv = (dnssd_private_t*)pub->dnssd_private;
    char device_id[3 * MAX_HWADDR_LEN];
    char features[22] = {0};

    if (utils_hwaddr_airplay(device_id, sizeof(device_id), pub->hw_addr, pub->hw_addr_len) < 0) {
        return -1;
    }

    snprintf(features, sizeof(features), "0x%X,0x%X", pub->features1, pub->features2);
    priv->mdnsd_airplay_record.length = 0;

    return mdnsd_txt_add(&priv->mdnsd_airplay_record, "deviceid", device_id) ||
           mdnsd_txt_add(&priv->mdnsd_airplay_record, "features", features) ||
           mdnsd_txt_add(&priv->mdnsd_airplay_record, "pw", pub->pin_pw ? "true" : "false") ||
           mdnsd_txt_add(&priv->mdnsd_airplay_record, "flags", "0x4") ||
           mdnsd_txt_add(&priv->mdnsd_airplay_record, "model", GLOBAL_MODEL) ||
           mdnsd_txt_add(&priv->mdnsd_airplay_record, "pk", pub->pk ? pub->pk : "") ||
           mdnsd_txt_add(&priv->mdnsd_airplay_record, "pi", AIRPLAY_PI) ||
           mdnsd_txt_add(&priv->mdnsd_airplay_record, "srcvers", AIRPLAY_SRCVERS) ||
           mdnsd_txt_add(&priv->mdnsd_airplay_record, "vv", AIRPLAY_VV);
}

static void bc_fill_mdnsd_airplay_service(dnssd_private_t* priv, mdnsd_service_t* service)
{
    memset(service, 0, sizeof(*service));
    snprintf(service->type, sizeof(service->type), "%s", "_airplay._tcp.local");
    snprintf(service->name, sizeof(service->name), "%s", priv->airplay_name);
    service->port = priv->airplay_port;
    service->txt = priv->mdnsd_airplay_record;
    service->registered = priv->airplay_registered;
}

static void bc_fill_mdnsd_raop_service(dnssd_private_t* priv, mdnsd_service_t* service)
{
    memset(service, 0, sizeof(*service));
    snprintf(service->type, sizeof(service->type), "%s", "_raop._tcp.local");
    snprintf(service->name, sizeof(service->name), "%s", priv->raop_name);
    service->port = priv->raop_port;
    service->txt = priv->mdnsd_raop_record;
    service->registered = priv->raop_registered;
}

static void bc_update_mdnsd(dnssd_private_t* priv)
{
    mdnsd_service_t airplay;
    mdnsd_service_t raop;
    bc_fill_mdnsd_airplay_service(priv, &airplay);
    bc_fill_mdnsd_raop_service(priv, &raop);
    mdnsd_set_services(priv->mdnsd, &airplay, &raop);
}

static void bc_bonjour_release_raop(dnssd_private_t* priv)
{
    if (priv->bonjour_raop_service && priv->DNSServiceRefDeallocate) {
        priv->DNSServiceRefDeallocate(priv->bonjour_raop_service);
        priv->bonjour_raop_service = NULL;
        if (priv->TXTRecordDeallocate) {
            priv->TXTRecordDeallocate(&priv->bonjour_raop_record);
        }
    }
}

static void bc_bonjour_release_airplay(dnssd_private_t* priv)
{
    if (priv->bonjour_airplay_service && priv->DNSServiceRefDeallocate) {
        priv->DNSServiceRefDeallocate(priv->bonjour_airplay_service);
        priv->bonjour_airplay_service = NULL;
        if (priv->TXTRecordDeallocate) {
            priv->TXTRecordDeallocate(&priv->bonjour_airplay_record);
        }
    }
}

static void bc_bonjour_cleanup_module(dnssd_private_t* priv)
{
    bc_bonjour_release_airplay(priv);
    bc_bonjour_release_raop(priv);
    if (priv->module) {
        FreeLibrary(priv->module);
        priv->module = NULL;
    }
}

static int bc_try_load_bonjour(dnssd_private_t* priv)
{
    HMODULE mod = LoadLibraryW(L"dnssd.dll");
    if (!mod) {
        return 0;
    }

    priv->module = mod;
    priv->DNSServiceRegister = (bc_DNSServiceRegister_t)GetProcAddress(mod, "DNSServiceRegister");
    priv->DNSServiceRefDeallocate = (bc_DNSServiceRefDeallocate_t)GetProcAddress(mod, "DNSServiceRefDeallocate");
    priv->DNSServiceRefSockFD = (bc_DNSServiceRefSockFD_t)GetProcAddress(mod, "DNSServiceRefSockFD");
    priv->DNSServiceProcessResult = (bc_DNSServiceProcessResult_t)GetProcAddress(mod, "DNSServiceProcessResult");
    priv->TXTRecordCreate = (bc_TXTRecordCreate_t)GetProcAddress(mod, "TXTRecordCreate");
    priv->TXTRecordSetValue = (bc_TXTRecordSetValue_t)GetProcAddress(mod, "TXTRecordSetValue");
    priv->TXTRecordGetLength = (bc_TXTRecordGetLength_t)GetProcAddress(mod, "TXTRecordGetLength");
    priv->TXTRecordGetBytesPtr = (bc_TXTRecordGetBytesPtr_t)GetProcAddress(mod, "TXTRecordGetBytesPtr");
    priv->TXTRecordDeallocate = (bc_TXTRecordDeallocate_t)GetProcAddress(mod, "TXTRecordDeallocate");

    if (!priv->DNSServiceRegister || !priv->DNSServiceRefDeallocate || !priv->TXTRecordCreate ||
        !priv->TXTRecordSetValue || !priv->TXTRecordGetLength || !priv->TXTRecordGetBytesPtr ||
        !priv->TXTRecordDeallocate) {
        FreeLibrary(mod);
        priv->module = NULL;
        return 0;
    }

    return 1;
}

static int bc_ensure_mdnsd_initialized(dnssd_private_t* priv, dnssd_t* pub, int* error)
{
    if (priv->mdnsd) {
        return 0;
    }
    if (bc_prepare_mdnsd_names(priv, pub)) {
        if (error) *error = DNSSD_ERROR_HWADDRLEN;
        return -1;
    }
    priv->mdnsd = mdnsd_init(priv->host_name);
    if (!priv->mdnsd) {
        if (error) *error = DNSSD_ERROR_OUTOFMEM;
        return -1;
    }
    return 0;
}

static int bc_fallback_to_mdnsd(dnssd_t* pub)
{
    dnssd_private_t* priv = (dnssd_private_t*)pub->dnssd_private;
    bc_bonjour_cleanup_module(priv);
    if (bc_ensure_mdnsd_initialized(priv, pub, NULL) != 0) {
        return -1;
    }
    priv->backend = BACKEND_MDNSD;

    /* If RAOP was already registered via Bonjour, re-publish it on mdnsd */
    if (priv->raop_registered && priv->raop_port > 0) {
        if (bc_build_mdnsd_raop_txt(pub) == 0) {
            bc_update_mdnsd(priv);
            if (mdnsd_start(priv->mdnsd) == 0) {
                mdnsd_announce(priv->mdnsd, MDNSD_TTL_SERVICE);
            }
        }
    }
    return 0;
}

const char* bc_dnssd_active_backend_name(const dnssd_t* dnssd_public)
{
    if (!dnssd_public || !dnssd_public->dnssd_private) {
        return "none";
    }
    const dnssd_private_t* priv = (const dnssd_private_t*)dnssd_public->dnssd_private;
    switch (priv->backend) {
    case BACKEND_BONJOUR: return "Apple Bonjour (dnssd.dll)";
    case BACKEND_MDNSD:   return "Built-in mDNS (lib/mdnsd)";
    default:              return "none";
    }
}

void* dnssd_private_init(dnssd_t* dnssd_public, int* error)
{
    if (error) *error = DNSSD_ERROR_NOERROR;
    if (!dnssd_public) {
        if (error) *error = DNSSD_ERROR_OUTOFMEM;
        return NULL;
    }

    dnssd_private_t* priv = (dnssd_private_t*)calloc(1, sizeof(dnssd_private_t));
    if (!priv) {
        if (error) *error = DNSSD_ERROR_OUTOFMEM;
        return NULL;
    }

    if (bc_try_load_bonjour(priv)) {
        priv->backend = BACKEND_BONJOUR;
        return priv;
    }

    if (bc_ensure_mdnsd_initialized(priv, dnssd_public, error) != 0) {
        free(priv);
        return NULL;
    }

    priv->backend = BACKEND_MDNSD;
    return priv;
}

void dnssd_private_unregister(void* dnssd_private)
{
    dnssd_private_t* priv = (dnssd_private_t*)dnssd_private;
    if (!priv) return;

    if (priv->backend == BACKEND_BONJOUR) {
        bc_bonjour_release_airplay(priv);
        bc_bonjour_release_raop(priv);
    }

    if (priv->mdnsd) {
        if (priv->airplay_registered) {
            mdnsd_service_t airplay;
            bc_fill_mdnsd_airplay_service(priv, &airplay);
            mdnsd_goodbye(priv->mdnsd, &airplay);
        }
        if (priv->raop_registered) {
            mdnsd_service_t raop;
            bc_fill_mdnsd_raop_service(priv, &raop);
            mdnsd_goodbye(priv->mdnsd, &raop);
        }
        bc_update_mdnsd(priv);
    }

    priv->airplay_registered = 0;
    priv->raop_registered = 0;
}

void dnssd_private_destroy(void* dnssd_private)
{
    dnssd_private_t* priv = (dnssd_private_t*)dnssd_private;
    if (!priv) return;

    dnssd_private_unregister(priv);
    bc_bonjour_cleanup_module(priv);

    if (priv->mdnsd) {
        mdnsd_stop(priv->mdnsd);
        mdnsd_destroy(priv->mdnsd);
        priv->mdnsd = NULL;
    }

    free(priv);
}

static int bc_register_raop_bonjour(dnssd_t* pub, dnssd_private_t* priv, unsigned short port)
{
    char servname[MAX_SERVNAME];
    char features[22] = {0};

    bc_bonjour_release_raop(priv);
    snprintf(features, sizeof(features), "0x%X,0x%X", pub->features1, pub->features2);

    if (utils_hwaddr_raop(servname, sizeof(servname), pub->hw_addr, pub->hw_addr_len) < 0) {
        return -1;
    }
    if (sizeof(servname) < strlen(servname) + 1 + (size_t)pub->name_len + 1) {
        return -2;
    }
    strncat(servname, "@", sizeof(servname) - strlen(servname) - 1);
    strncat(servname, pub->name, sizeof(servname) - strlen(servname) - 1);

    const char* pk_str = pub->pk ? pub->pk : "";
    priv->TXTRecordCreate(&priv->bonjour_raop_record, 0, NULL);
    priv->TXTRecordSetValue(&priv->bonjour_raop_record, "ch", (uint8_t)strlen(RAOP_CH), RAOP_CH);
    priv->TXTRecordSetValue(&priv->bonjour_raop_record, "cn", (uint8_t)strlen(RAOP_CN), RAOP_CN);
    priv->TXTRecordSetValue(&priv->bonjour_raop_record, "da", (uint8_t)strlen(RAOP_DA), RAOP_DA);
    priv->TXTRecordSetValue(&priv->bonjour_raop_record, "et", (uint8_t)strlen(RAOP_ET), RAOP_ET);
    priv->TXTRecordSetValue(&priv->bonjour_raop_record, "vv", (uint8_t)strlen(RAOP_VV), RAOP_VV);
    priv->TXTRecordSetValue(&priv->bonjour_raop_record, "ft", (uint8_t)strlen(features), features);
    priv->TXTRecordSetValue(&priv->bonjour_raop_record, "am", (uint8_t)strlen(GLOBAL_MODEL), GLOBAL_MODEL);
    priv->TXTRecordSetValue(&priv->bonjour_raop_record, "md", (uint8_t)strlen(RAOP_MD), RAOP_MD);
    priv->TXTRecordSetValue(&priv->bonjour_raop_record, "rhd", (uint8_t)strlen(RAOP_RHD), RAOP_RHD);

    switch (pub->pin_pw) {
    case 1:
        priv->TXTRecordSetValue(&priv->bonjour_raop_record, "pw", 4, "true");
        priv->TXTRecordSetValue(&priv->bonjour_raop_record, "sf", 4, "0x8c");
        break;
    case 2:
    case 3:
        priv->TXTRecordSetValue(&priv->bonjour_raop_record, "pw", 4, "true");
        priv->TXTRecordSetValue(&priv->bonjour_raop_record, "sf", 4, "0x84");
        break;
    default:
        priv->TXTRecordSetValue(&priv->bonjour_raop_record, "pw", 5, "false");
        priv->TXTRecordSetValue(&priv->bonjour_raop_record, "sf", (uint8_t)strlen(RAOP_SF), RAOP_SF);
        break;
    }

    priv->TXTRecordSetValue(&priv->bonjour_raop_record, "sr", (uint8_t)strlen(RAOP_SR), RAOP_SR);
    priv->TXTRecordSetValue(&priv->bonjour_raop_record, "ss", (uint8_t)strlen(RAOP_SS), RAOP_SS);
    priv->TXTRecordSetValue(&priv->bonjour_raop_record, "sv", (uint8_t)strlen(RAOP_SV), RAOP_SV);
    priv->TXTRecordSetValue(&priv->bonjour_raop_record, "tp", (uint8_t)strlen(RAOP_TP), RAOP_TP);
    priv->TXTRecordSetValue(&priv->bonjour_raop_record, "txtvers", (uint8_t)strlen(RAOP_TXTVERS), RAOP_TXTVERS);
    priv->TXTRecordSetValue(&priv->bonjour_raop_record, "vs", (uint8_t)strlen(RAOP_VS), RAOP_VS);
    priv->TXTRecordSetValue(&priv->bonjour_raop_record, "vn", (uint8_t)strlen(RAOP_VN), RAOP_VN);
    priv->TXTRecordSetValue(&priv->bonjour_raop_record, "pk", (uint8_t)strlen(pk_str), pk_str);

    bc_DNSServiceErrorType retval = priv->DNSServiceRegister(
        &priv->bonjour_raop_service,
        0,
        0,
        servname,
        "_raop._tcp",
        NULL,
        NULL,
        htons(port),
        priv->TXTRecordGetLength(&priv->bonjour_raop_record),
        priv->TXTRecordGetBytesPtr(&priv->bonjour_raop_record),
        bc_bonjour_register_cb,
        NULL);

    if (retval != BC_BONJOUR_ERR_NOERROR) {
        priv->TXTRecordDeallocate(&priv->bonjour_raop_record);
        priv->bonjour_raop_service = NULL;
        return (int)retval;
    }

    return 0;
}

static int bc_register_airplay_bonjour(dnssd_t* pub, dnssd_private_t* priv, unsigned short port)
{
    char device_id[3 * MAX_HWADDR_LEN];
    char features[22] = {0};

    bc_bonjour_release_airplay(priv);
    snprintf(features, sizeof(features), "0x%X,0x%X", pub->features1, pub->features2);

    if (utils_hwaddr_airplay(device_id, sizeof(device_id), pub->hw_addr, pub->hw_addr_len) < 0) {
        return -1;
    }

    const char* pk_str = pub->pk ? pub->pk : "";
    priv->TXTRecordCreate(&priv->bonjour_airplay_record, 0, NULL);
    priv->TXTRecordSetValue(&priv->bonjour_airplay_record, "deviceid", (uint8_t)strlen(device_id), device_id);
    priv->TXTRecordSetValue(&priv->bonjour_airplay_record, "features", (uint8_t)strlen(features), features);
    priv->TXTRecordSetValue(&priv->bonjour_airplay_record, "pw", pub->pin_pw ? 4 : 5, pub->pin_pw ? "true" : "false");
    priv->TXTRecordSetValue(&priv->bonjour_airplay_record, "flags", 3, "0x4");
    priv->TXTRecordSetValue(&priv->bonjour_airplay_record, "model", (uint8_t)strlen(GLOBAL_MODEL), GLOBAL_MODEL);
    priv->TXTRecordSetValue(&priv->bonjour_airplay_record, "pk", (uint8_t)strlen(pk_str), pk_str);
    priv->TXTRecordSetValue(&priv->bonjour_airplay_record, "pi", (uint8_t)strlen(AIRPLAY_PI), AIRPLAY_PI);
    priv->TXTRecordSetValue(&priv->bonjour_airplay_record, "srcvers", (uint8_t)strlen(AIRPLAY_SRCVERS), AIRPLAY_SRCVERS);
    priv->TXTRecordSetValue(&priv->bonjour_airplay_record, "vv", (uint8_t)strlen(AIRPLAY_VV), AIRPLAY_VV);

    bc_DNSServiceErrorType retval = priv->DNSServiceRegister(
        &priv->bonjour_airplay_service,
        0,
        0,
        pub->name,
        "_airplay._tcp",
        NULL,
        NULL,
        htons(port),
        priv->TXTRecordGetLength(&priv->bonjour_airplay_record),
        priv->TXTRecordGetBytesPtr(&priv->bonjour_airplay_record),
        bc_bonjour_register_cb,
        NULL);

    if (retval != BC_BONJOUR_ERR_NOERROR) {
        priv->TXTRecordDeallocate(&priv->bonjour_airplay_record);
        priv->bonjour_airplay_service = NULL;
        return (int)retval;
    }

    return 0;
}

static int bc_register_raop_mdnsd(dnssd_t* pub, dnssd_private_t* priv, unsigned short port)
{
    if (bc_build_mdnsd_raop_txt(pub)) {
        return -1;
    }
    priv->raop_port = port;
    priv->raop_registered = 1;
    bc_update_mdnsd(priv);

    int ret = mdnsd_start(priv->mdnsd);
    if (!ret) {
        mdnsd_announce(priv->mdnsd, MDNSD_TTL_SERVICE);
    }
    return ret;
}

static int bc_register_airplay_mdnsd(dnssd_t* pub, dnssd_private_t* priv, unsigned short port)
{
    if (bc_build_mdnsd_airplay_txt(pub)) {
        return -1;
    }
    priv->airplay_port = port;
    priv->airplay_registered = 1;
    bc_update_mdnsd(priv);

    int ret = mdnsd_start(priv->mdnsd);
    if (!ret) {
        mdnsd_announce(priv->mdnsd, MDNSD_TTL_SERVICE);
    }
    return ret;
}

int dnssd_register_raop(dnssd_t* dnssd_public, unsigned short port)
{
    assert(dnssd_public);
    assert(dnssd_public->dnssd_private);
    dnssd_private_t* priv = (dnssd_private_t*)dnssd_public->dnssd_private;

    priv->raop_port = port;
    if (priv->backend == BACKEND_BONJOUR) {
        int rc = bc_register_raop_bonjour(dnssd_public, priv, port);
        if (rc == 0) {
            priv->raop_registered = 1;
            return 0;
        }
        /* Bonjour DLL present but daemon stopped or failed: fall back transparently to built-in mdnsd */
        if (bc_fallback_to_mdnsd(dnssd_public) != 0) {
            return rc;
        }
    }

    return bc_register_raop_mdnsd(dnssd_public, priv, port);
}

int dnssd_register_airplay(dnssd_t* dnssd_public, unsigned short port)
{
    assert(dnssd_public);
    assert(dnssd_public->dnssd_private);
    dnssd_private_t* priv = (dnssd_private_t*)dnssd_public->dnssd_private;

    priv->airplay_port = port;
    if (priv->backend == BACKEND_BONJOUR) {
        int rc = bc_register_airplay_bonjour(dnssd_public, priv, port);
        if (rc == 0) {
            priv->airplay_registered = 1;
            return 0;
        }
        if (bc_fallback_to_mdnsd(dnssd_public) != 0) {
            return rc;
        }
    }

    return bc_register_airplay_mdnsd(dnssd_public, priv, port);
}

const char* dnssd_get_raop_txt(dnssd_t* dnssd_public, int* length)
{
    assert(dnssd_public);
    assert(dnssd_public->dnssd_private);
    assert(length);
    dnssd_private_t* priv = (dnssd_private_t*)dnssd_public->dnssd_private;

    if (priv->backend == BACKEND_BONJOUR && priv->TXTRecordGetLength && priv->TXTRecordGetBytesPtr) {
        *length = priv->TXTRecordGetLength(&priv->bonjour_raop_record);
        return (const char*)priv->TXTRecordGetBytesPtr(&priv->bonjour_raop_record);
    }

    *length = priv->mdnsd_raop_record.length;
    return (const char*)priv->mdnsd_raop_record.bytes;
}

const char* dnssd_get_airplay_txt(dnssd_t* dnssd_public, int* length)
{
    assert(dnssd_public);
    assert(dnssd_public->dnssd_private);
    assert(length);
    dnssd_private_t* priv = (dnssd_private_t*)dnssd_public->dnssd_private;

    if (priv->backend == BACKEND_BONJOUR && priv->TXTRecordGetLength && priv->TXTRecordGetBytesPtr) {
        *length = priv->TXTRecordGetLength(&priv->bonjour_airplay_record);
        return (const char*)priv->TXTRecordGetBytesPtr(&priv->bonjour_airplay_record);
    }

    *length = priv->mdnsd_airplay_record.length;
    return (const char*)priv->mdnsd_airplay_record.bytes;
}

void dnssd_unregister_raop(dnssd_t* dnssd_public)
{
    assert(dnssd_public);
    assert(dnssd_public->dnssd_private);
    dnssd_private_t* priv = (dnssd_private_t*)dnssd_public->dnssd_private;

    if (priv->backend == BACKEND_BONJOUR) {
        bc_bonjour_release_raop(priv);
        priv->raop_registered = 0;
        return;
    }

    if (priv->raop_registered && priv->mdnsd) {
        mdnsd_service_t service;
        bc_fill_mdnsd_raop_service(priv, &service);
        mdnsd_goodbye(priv->mdnsd, &service);
        priv->raop_registered = 0;
        bc_update_mdnsd(priv);
    }

    if (!priv->airplay_registered && priv->mdnsd) {
        mdnsd_stop(priv->mdnsd);
    }
}

void dnssd_unregister_airplay(dnssd_t* dnssd_public)
{
    assert(dnssd_public);
    assert(dnssd_public->dnssd_private);
    dnssd_private_t* priv = (dnssd_private_t*)dnssd_public->dnssd_private;

    if (priv->backend == BACKEND_BONJOUR) {
        bc_bonjour_release_airplay(priv);
        priv->airplay_registered = 0;
        return;
    }

    if (priv->airplay_registered && priv->mdnsd) {
        mdnsd_service_t service;
        bc_fill_mdnsd_airplay_service(priv, &service);
        mdnsd_goodbye(priv->mdnsd, &service);
        priv->airplay_registered = 0;
        bc_update_mdnsd(priv);
    }

    if (!priv->raop_registered && priv->mdnsd) {
        mdnsd_stop(priv->mdnsd);
    }
}

int dnssd_get_service_fd(dnssd_t* dnssd_public, int service)
{
    if (!dnssd_public || !dnssd_public->dnssd_private) {
        return -1;
    }
    dnssd_private_t* priv = (dnssd_private_t*)dnssd_public->dnssd_private;
    if (priv->backend != BACKEND_BONJOUR || !priv->DNSServiceRefSockFD || !priv->DNSServiceProcessResult) {
        return -1;
    }

    bc_DNSServiceRef ref = NULL;
    if (service == DNSSD_SERVICE_RAOP) {
        ref = priv->bonjour_raop_service;
    } else if (service == DNSSD_SERVICE_AIRPLAY) {
        ref = priv->bonjour_airplay_service;
    }

    if (!ref) {
        return -1;
    }
    return priv->DNSServiceRefSockFD(ref);
}

int dnssd_process_service(dnssd_t* dnssd_public, int service)
{
    if (!dnssd_public || !dnssd_public->dnssd_private) {
        return -1;
    }
    dnssd_private_t* priv = (dnssd_private_t*)dnssd_public->dnssd_private;
    if (priv->backend != BACKEND_BONJOUR || !priv->DNSServiceProcessResult) {
        return -1;
    }

    bc_DNSServiceRef ref = NULL;
    if (service == DNSSD_SERVICE_RAOP) {
        ref = priv->bonjour_raop_service;
    } else if (service == DNSSD_SERVICE_AIRPLAY) {
        ref = priv->bonjour_airplay_service;
    }

    if (!ref) {
        return -1;
    }
    return (int)priv->DNSServiceProcessResult(ref);
}

void dnssd_error_text(int* dnssd_error, const char* appname)
{
    (void)appname;
    printf("*** dnssd_implementation: hybrid Windows (dnssd.dll / lib/mdnsd)\n");
    if (dnssd_error) {
        printf("    error code: %d\n", *dnssd_error);
    }
}
