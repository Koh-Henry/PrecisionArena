#include "pa_policy.h"

uint32_t __cdecl pa_policy_version(void) {
    return 1;
}

int32_t __cdecl pa_recommend(uint32_t abi, uint32_t core, uint32_t ranked, uint32_t protection,
                             pa_result* result, uint32_t size) {
    if (abi != pa_policy_version() || !result || size != sizeof(pa_result) ||
        core > 5 || ranked > 5 || protection > 5) {
        return -1;
    }

    const uint32_t observations[] = {core, ranked, protection};
    for (uint32_t i = 0; i < 3; ++i) {
        if (observations[i] > 1) {
            *result = {i + 1, observations[i], i + 1};
            return 0;
        }
    }
    *result = {};
    return 0;
}
