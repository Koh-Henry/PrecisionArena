#define PA_BRIDGE_EXPORTS
#include "pa_bridge.h"

extern "C" PA_BRIDGE_API uint32_t __cdecl pa_bridge_abi_version(void)
{
    return PA_BRIDGE_ABI_VERSION;
}

extern "C" PA_BRIDGE_API int32_t __cdecl pa_bridge_checksum(const uint8_t* data, int32_t length, uint32_t* out)
{
    if (out == nullptr || (data == nullptr && length > 0))
    {
        return PA_BRIDGE_NULL_POINTER;
    }

    if (length < 0)
    {
        return PA_BRIDGE_NEGATIVE_LENGTH;
    }

    uint32_t hash = 2166136261u;
    for (int32_t i = 0; i < length; i++)
    {
        hash ^= data[i];
        hash *= 16777619u;
    }

    *out = hash;
    return PA_BRIDGE_OK;
}
