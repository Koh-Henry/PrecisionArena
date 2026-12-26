#include "pa_policy.h"

// Negative fixtures. A version mismatch must never reach the recommendation call.
uint32_t __cdecl pa_policy_version(void) {
    return PA_VERSION;
}

int32_t __cdecl pa_recommend(uint32_t, uint32_t, uint32_t, uint32_t, pa_result* result, uint32_t) {
    *result = {1, 5, 1};
    return PA_VERSION == 1 ? -1 : 0;
}
