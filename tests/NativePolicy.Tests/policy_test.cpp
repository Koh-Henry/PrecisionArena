#include "../../native/policy/pa_policy.h"
#include <cassert>
#include <cstdio>

int main() {
    static_assert(sizeof(pa_result) == 12);
    assert(pa_policy_version() == 1);
    for (uint32_t c = 0; c < 6; ++c) {
        for (uint32_t r = 0; r < 6; ++r) {
            for (uint32_t p = 0; p < 6; ++p) {
                pa_result result{99, 99, 99};
                assert(pa_recommend(1, c, r, p, &result, sizeof result) == 0);
                const pa_result expected = c >= 2 ? pa_result{1, c, 1}
                    : r >= 2 ? pa_result{2, r, 2}
                    : p >= 2 ? pa_result{3, p, 3} : pa_result{0, 0, 0};
                assert(result.group == expected.group && result.reason == expected.reason && result.action == expected.action);
            }
        }
    }
    pa_result sentinel{42, 43, 44};
    assert(pa_recommend(2, 0, 0, 0, &sentinel, 12) != 0);
    assert(pa_recommend(1, 0, 0, 0, nullptr, 12) != 0);
    assert(pa_recommend(1, 0, 0, 0, &sentinel, 11) != 0);
    assert(pa_recommend(1, 6, 0, 0, &sentinel, 12) != 0);
    assert(pa_recommend(1, 5, UINT32_MAX, 0, &sentinel, 12) != 0);
    assert(pa_recommend(1, 4, 4, 6, &sentinel, 12) != 0);
    assert(sentinel.group == 42 && sentinel.reason == 43 && sentinel.action == 44);
    std::puts("POLICY PASS 216 vectors and invalid calls");
}
