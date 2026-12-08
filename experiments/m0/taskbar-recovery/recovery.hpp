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
    static constexpr std::array<Time,4> backoff{100, 250, 500, 1000}; // five fast attempts including the initial probe
    static constexpr std::array<Time,4> degradedBackoff{5000, 15000, 30000, 60000};
    std::optional<Time> nextDeadline() const { return due_; } // arm a one-shot only if present
    bool degraded() const { return degraded_; }
    bool active(Ticket t) const { return running_ && t==*running_; }
    // Owner must cancel/disarm its platform timer on stop. Already queued ticks and
    // completions become harmless; a bare broadcast cannot re-enable a disabled mode.
    void stop() {
        enabled_=false; ++epoch_; running_.reset(); due_.reset(); verifyAgain_=false;
        failed_=slowStep_=0; degraded_=false;
    }
    void start(Time now) { if (!enabled_) { enabled_=true; notify(now); } }
    void notify(Time now) { // bare shell broadcast, potentially duplicated
        if (!enabled_) return;
        if (running_) { verifyAgain_ = true; return; }
        if (due_) return; // a duplicate must not defeat backoff
        failed_=slowStep_=0; degraded_=false; due_=now;
    }
    // Only for a separately confirmed target change/loss, NOT each broadcast.
    // Invalidates old asynchronous completions without crediting them to a new shell.
    void invalidate(Time now) {
        if (!enabled_) return;
        ++epoch_; running_.reset(); verifyAgain_=false;
        failed_=slowStep_=0; degraded_=false; due_=now;
    }
    std::optional<Ticket> begin(Time now) {
        if (!due_ || now < *due_ || running_) return std::nullopt;
        due_.reset(); running_=Ticket{epoch_, ++sequence_}; return running_;
    }
    // 'verified' means the adapter positively probed the current
    // binding, or established it and rechecked identity; never just queued work.
    bool finish(Ticket t, bool verified, Time now) {
        if (!active(t)) return false;
        running_.reset();
        if (verified) {
            failed_=slowStep_=0; degraded_=false;
            if (verifyAgain_) due_=now;
        } else if (failed_ < backoff.size()) {
            due_=after(now,backoff[failed_++]); // a duplicate cannot skip this delay
        } else {
            // A late shell might never emit another broadcast. Keep just one pending
            // one-shot, with a slow rate cap and zero work between deadlines.
            degraded_=true; due_=after(now,degradedBackoff[slowStep_]);
            if (slowStep_+1<degradedBackoff.size()) ++slowStep_;
        }
        verifyAgain_=false; return true;
    }
private:
    std::optional<Time> due_;
    std::optional<Ticket> running_;
    std::uint64_t epoch_=1,sequence_=0;
    std::size_t failed_=0,slowStep_=0; bool verifyAgain_=false,degraded_=false,enabled_=true;
};
}
