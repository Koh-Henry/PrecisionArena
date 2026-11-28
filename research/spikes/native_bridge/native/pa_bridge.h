/* R1 native bridge spike: one fixed-width, versioned C function behind a C ABI. Lab code; never shipped. */
#pragma once
#include <stdint.h>

#ifdef PA_BRIDGE_EXPORTS
#define PA_BRIDGE_API __declspec(dllexport)
#else
#define PA_BRIDGE_API __declspec(dllimport)
#endif

/* The build sets 2 for the mismatch test DLL. */
#ifndef PA_BRIDGE_ABI_VERSION
#define PA_BRIDGE_ABI_VERSION 1
#endif

#define PA_BRIDGE_OK 0
#define PA_BRIDGE_NULL_POINTER (-1)
#define PA_BRIDGE_NEGATIVE_LENGTH (-2)

#ifdef __cplusplus
extern "C" {
#endif

/* The ABI version this DLL implements. The managed side refuses anything but 1. */
PA_BRIDGE_API uint32_t __cdecl pa_bridge_abi_version(void);

/*
 * FNV-1a (32-bit) over data[0..length). The caller owns every buffer; nothing is allocated, retained or called back.
 * Returns PA_BRIDGE_OK, PA_BRIDGE_NULL_POINTER (out is null, or data is null with length > 0) or PA_BRIDGE_NEGATIVE_LENGTH.
 * *out is written only on PA_BRIDGE_OK.
 */
PA_BRIDGE_API int32_t __cdecl pa_bridge_checksum(const uint8_t* data, int32_t length, uint32_t* out);

#ifdef __cplusplus
}
#endif
