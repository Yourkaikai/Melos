#pragma once
#include <array>
#include <cstdint>
#include <limits>
#include <optional>

namespace m0 {
using Time = std::uint64_t; // monotonic milliseconds; not wall-clock dates
struct Ticket { std::uint64_t epoch, sequence; };
inline bool operator==(Ticket a, Ticket b) { return a.epoch == b.epoch && a.sequence == b.sequence; }
inline Time after(Time now, Time delta) {
    constexpr auto max = (std::numeric_limits<Time>::max)();
    return max - now < delta ? max : now + delta;
}

// Single-thread owner (the UI coordinator), including completion callbacks.
// A TaskbarCreated broadcast has no reliable instance ID: it requests a fresh
// probe, not a blind second registration. Probe/registration are adapter work.
class Recovery {
public:
    static constexpr std::array<Time,4> backoff{100, 250, 500, 1000}; // five total attempts
    static constexpr Time cooldown = 5000;
    void notify(Time now) { // bare shell broadcast, potentially duplicated
        if (running_) { verifyAgain_ = true; return; }
        if (due_ || (exhaustedUntil_ && now < *exhaustedUntil_)) return;
        exhaustedUntil_.reset(); failed_=0; due_=now;
    }
    // Only for a separately confirmed target change/loss, NOT each broadcast.
    // Invalidates old asynchronous completions without crediting them to a new shell.
    void invalidate(Time now) {
        ++epoch_; running_.reset(); verifyAgain_=false; failed_=0;
        exhaustedUntil_.reset(); due_=now;
    }
    std::optional<Ticket> begin(Time now) {
        if (!due_ || now < *due_ || running_) return std::nullopt;
        due_.reset(); running_=Ticket{epoch_, ++sequence_}; return running_;
    }
    // 'verified' means the adapter positively probed the current
    // binding, or established it and rechecked identity; never just queued work.
    bool finish(Ticket t, bool verified, Time now) {
        if (!running_ || !(t == *running_)) return false;
        running_.reset();
        if (verified) {
            failed_=0; if (verifyAgain_) due_=now;
        } else if (failed_ < backoff.size()) {
            due_=after(now,backoff[failed_++]); // a duplicate cannot skip this delay
        } else {
            exhaustedUntil_=after(now,cooldown); // no periodic poll in exhausted state
        }
        verifyAgain_=false; return true;
    }
private:
    std::optional<Time> due_,exhaustedUntil_;
    std::optional<Ticket> running_;
    std::uint64_t epoch_=1,sequence_=0;
    std::size_t failed_=0; bool verifyAgain_=false;
};
}
