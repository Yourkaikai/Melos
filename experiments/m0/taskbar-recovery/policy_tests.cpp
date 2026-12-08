#include "recovery.hpp"
#include "geometry.hpp"
#include <cstdlib>
#include <iostream>
#include <limits>
#include <stdexcept>
#include <string>
#include <vector>
#define CHECK(x) do { if (!(x)) throw std::runtime_error(std::string(__func__)+":"+std::to_string(__LINE__)+": "+#x); } while(false)
using namespace m0;

// An owned in-memory shell adapter; it does NOT use Explorer or Shell_NotifyIcon.
// A resource/key may be numerically reused; identity uses a separate incarnation.
struct FakeShell {
    int incarnation=1; bool discoverable=true, bound=false;
    int writes=0, probes=0;
    std::optional<int> probe() { ++probes; return discoverable?std::optional<int>(incarnation):std::nullopt; }
    bool reconcile(int expected) {
        if (!discoverable || expected!=incarnation) return false;
        if (!bound) { bound=true; ++writes; }
        return bound && expected==incarnation;
    }
    void replace() { ++incarnation; bound=false; }
};
static bool tick(Recovery& r, FakeShell& s, Time t) {
    auto ticket=r.begin(t); if(!ticket) return false;
    auto id=s.probe();
    CHECK(r.finish(*ticket,id && s.reconcile(*id),t)); return true;
}
static void duplicates() {
    Recovery r; FakeShell s;
    for(int i=0;i<100;++i) r.notify(0);
    CHECK(tick(r,s,0) && s.probes==1 && s.writes==1);
    CHECK(!tick(r,s,0));
    r.notify(1); CHECK(tick(r,s,1) && s.probes==2 && s.writes==1);
    // Even with no identity change, a host that lost its registered state is repaired.
    s.bound=false; r.notify(2); CHECK(tick(r,s,2) && s.writes==2);
    s.replace(); r.notify(3); CHECK(tick(r,s,3) && s.writes==3);
}
static void late_host_and_backoff() {
    Recovery r; FakeShell s; s.discoverable=false;
    r.notify(10); CHECK(tick(r,s,10));
    for(Time t=11;t<110;++t) { r.notify(t); CHECK(!tick(r,s,t)); }
    CHECK(tick(r,s,110)); CHECK(s.probes==2 && s.writes==0);
    s.discoverable=true; CHECK(!tick(r,s,359)); CHECK(tick(r,s,360));
    CHECK(s.writes==1 && s.probes==3); CHECK(!tick(r,s,99999));
}
static void generation_and_stale_callbacks() {
    Recovery r; FakeShell s; r.notify(10); auto old=r.begin(10); auto oldTarget=s.probe();
    CHECK(old && oldTarget);
    s.replace(); r.invalidate(11); auto next=r.begin(11); CHECK(next && !( *old == *next ));
    CHECK(!s.reconcile(*oldTarget)); CHECK(!r.finish(*old,true,11)); CHECK(!r.begin(11));
    CHECK(s.reconcile(*s.probe())); CHECK(r.finish(*next,true,11));
    CHECK(!r.finish(*next,false,12)); CHECK(s.writes==1 && !r.begin(999));
}
static void in_flight_and_budget() {
    Recovery r; r.notify(0); auto first=r.begin(0); CHECK(first);
    for(int i=0;i<64;++i) r.notify(0);
    CHECK(r.finish(*first,true,1)); auto verification=r.begin(1); CHECK(verification);
    CHECK(!r.finish(*first,false,1)); CHECK(r.finish(*verification,true,1)); CHECK(!r.begin(1));
    FakeShell s; s.discoverable=false; Recovery limited; limited.notify(0);
    for (Time now: {0u,100u,350u,850u,1850u}) CHECK(tick(limited,s,now));
    CHECK(s.probes==5); CHECK(!tick(limited,s,6848)); // no endless timer
    limited.notify(6849); CHECK(!tick(limited,s,6849)); // no duplicate storm
    limited.notify(6850); CHECK(tick(limited,s,6850)); CHECK(s.probes==6);
    // A confirmed new incarnation can be handled before a now-obsolete retry.
    s.replace(); s.discoverable=true; limited.invalidate(6851); CHECK(tick(limited,s,6851) && s.writes==1);
}
static bool same(Rect a,Rect b) { return a.l==b.l && a.t==b.t && a.r==b.r && a.b==b.b; }
static void geometry_fixtures() {
    std::vector<Monitor> desk{{{-1920,0,0,1040},96},{{0,-100,2560,1300},144}};
    auto a=recover({-1800,80,-1250,680},desk); CHECK(a && !a->moved && a->monitor==0);
    a=recover({2700,100,3050,500},desk); CHECK(a && a->moved && a->monitor==1 && same(a->rect,{2210,100,2560,500}));
    a=recover({-2200,-200,-200,-20},desk); CHECK(a && a->moved && a->monitor==0 && same(a->rect,{-1920,0,0,180}));
    a=recover({50,40,250,140},{}); CHECK(!a);
    a=recover({50,40,50,140},desk); CHECK(!a);
    a=recover({50,40,250,140},{{{0,0,-5,10},96}}); CHECK(!a);
    // Bounding rectangle contains the central horizontal gap but neither monitor does.
    std::vector<Monitor> gapDesk{{{0,0,100,100},96},{{300,0,400,100},192}};
    a=recover({245,10,275,40},gapDesk); CHECK(a && a->moved && a->monitor==1 && same(a->rect,{300,10,330,40}));
    a=recover({140,0,260,80},gapDesk); CHECK(a && a->monitor==0); // equal gap: stable tie
    // Only a 70px grab strip is visible: usable at 96 DPI but not at 144/192 DPI.
    Rect edge{930,100,1130,200};
    a=recover(edge,{{{0,0,1000,800},96}}); CHECK(a && !a->moved);
    for(auto dpi:{144u,192u}) { a=recover(edge,{{{0,0,1000,800},dpi}}); CHECK(a && a->moved && same(a->rect,{800,100,1000,200})); }
    // Regression: vertically staggered displays create empty space in their bounding rectangle.
    a=recover({2100,450,2470,700},{{{0,0,1920,1080},96},{{1920,-800,3840,280},96}});
    CHECK(a && a->moved && a->monitor==1 && same(a->rect,{2100,30,2470,280}));
    // Same physical card; only its bottom (no title) or 1px of title is reachable.
    a=recover({300,-75,600,25},{{{0,0,1000,800},96}}); CHECK(a && a->moved && a->rect.t==0);
    a=recover({999,300,1100,400},{{{0,0,1000,800},96}}); CHECK(a && a->moved && a->rect.r==1000);
    a=recover({-20000,-10000,30000,40000},{{{-1280,-720,0,0},96}}); CHECK(a && a->moved && same(a->rect,{-1280,-720,0,0}));
    constexpr auto lo=(std::numeric_limits<Coord>::min)(), hi=(std::numeric_limits<Coord>::max)();
    a=recover({lo,lo,lo+40,lo+50},{{{hi-1000,hi-1000,hi,hi},96}}); CHECK(a && a->moved && a->rect.l==hi-1000);
}
int main() {
    try {
        duplicates(); std::cout<<"PASS duplicate bursts, verify before binding, same-target loss, fresh target\n";
        late_host_and_backoff(); std::cout<<"PASS delayed shell target, no bypass of backoff\n";
        generation_and_stale_callbacks(); std::cout<<"PASS changed target, old callbacks and duplicate completions ignored\n";
        in_flight_and_budget(); std::cout<<"PASS concurrent notifications coalesced, bounded retries and cooldown\n";
        geometry_fixtures(); std::cout<<"PASS per-monitor physical-coordinate fixtures including 96/144/192 DPI, negative coordinates, gaps and oversized window\n";
        return EXIT_SUCCESS;
    } catch(const std::exception& e) { std::cerr<<"FAIL "<<e.what()<<'\n'; return EXIT_FAILURE; }
}
