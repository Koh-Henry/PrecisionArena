#pragma once
#include <stdint.h>

#ifdef PA_BUILD
#define PA_API __declspec(dllexport)
#else
#define PA_API __declspec(dllimport)
#endif

#ifdef __cplusplus
extern "C" {
#endif
typedef struct pa_result {
    uint32_t group;   /* none, core, ranked, protection */
    uint32_t reason;  /* match, not applicable, unreadable, changed, wrong version, missing */
    uint32_t action;  /* none, extract game, restore ranked, extract matching package */
} pa_result;

PA_API uint32_t __cdecl pa_policy_version(void);
/* Returns zero on success. No retained storage. Invalid requests leave the caller's buffer untouched. */
PA_API int32_t __cdecl pa_recommend(uint32_t abi, uint32_t core, uint32_t ranked, uint32_t protection,
                                    pa_result* result, uint32_t size);
#ifdef __cplusplus
}
#endif
