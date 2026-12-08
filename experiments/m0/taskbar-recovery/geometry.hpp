#pragma once
#include <algorithm>
#include <cstdint>
#include <optional>
#include <vector>

namespace m0 {
using Coord = std::int32_t;
using Wide = std::int64_t;
struct Rect { Coord l,t,r,b; }; // physical pixels, right/bottom exclusive
struct Monitor { Rect work; unsigned dpi; };
struct Placement { Rect rect; std::size_t monitor; bool moved; };
inline Wide width(Rect v) { return static_cast<Wide>(v.r)-v.l; }
inline Wide height(Rect v) { return static_cast<Wide>(v.b)-v.t; }
inline bool valid(Rect v) { return width(v)>0 && height(v)>0; }
inline Wide overlap(Coord a,Coord b,Coord c,Coord d) {
    return std::max<Wide>(0,static_cast<Wide>(std::min(b,d))-std::max(a,c));
}
inline Wide gap(Coord a,Coord b,Coord c,Coord d) {
    return std::max<Wide>({0, static_cast<Wide>(c)-b, static_cast<Wide>(a)-d});
}
inline Wide dipPx(unsigned dip,unsigned dpi) {
    if (dpi < 48 || dpi > 960) dpi=96; // unknown fixture/monitor fallback
    return (static_cast<Wide>(dip)*dpi+48)/96;
}
// Squared distance can need 65 bits with int32 virtual coordinates. A carry + low
// word is exact even on MSVC, where long double has only double precision.
struct Distance { bool carry; std::uint64_t low; };
inline bool nearer(Distance a,Distance b) { return a.carry!=b.carry ? !a.carry : a.low<b.low; }
inline Distance squared(Wide x,Wide y) {
    auto dx=static_cast<std::uint64_t>(x),dy=static_cast<std::uint64_t>(y);
    auto a=dx*dx,b=dy*dy,sum=a+b;
    return {sum<a,sum};
}
// Keep an already usable window; a gap in the virtual bounding rectangle is NOT a monitor.
// Otherwise choose most pixels overlapped, then smallest rectangle-to-rectangle distance;
// ties are stable by input order. Fit even an oversized card inside the chosen work area.
inline std::optional<Placement> recover(Rect card,const std::vector<Monitor>& displays) {
    if (!valid(card)) return std::nullopt;
    std::optional<std::size_t> best; std::uint64_t bestArea=0; Distance bestDist{};
    for (std::size_t i=0;i<displays.size();++i) {
        const auto& m=displays[i]; auto w=m.work;
        if (!valid(w)) continue;
        // A draggable strip must be fully visible vertically and wide enough horizontally.
        auto strip=std::min({dipPx(24,m.dpi),height(card),height(w)});
        auto grab=std::min({dipPx(64,m.dpi),width(card),width(w)});
        auto visibleX=overlap(card.l,card.r,w.l,w.r);
        if (width(card)<=width(w) && height(card)<=height(w) && visibleX>=grab &&
            card.t>=w.t && static_cast<Wide>(card.t)+strip<=w.b)
            return Placement{card,i,false};
        auto area=static_cast<std::uint64_t>(visibleX)*static_cast<std::uint64_t>(overlap(card.t,card.b,w.t,w.b));
        auto dist=squared(gap(card.l,card.r,w.l,w.r),gap(card.t,card.b,w.t,w.b));
        if (!best || area>bestArea || (area==bestArea && nearer(dist,bestDist))) {
            best=i; bestArea=area; bestDist=dist;
        }
    }
    if (!best) return std::nullopt;
    auto w=displays[*best].work; auto cw=std::min(width(card),width(w)), ch=std::min(height(card),height(w));
    auto x=std::clamp<Wide>(card.l,w.l,static_cast<Wide>(w.r)-cw);
    auto y=std::clamp<Wide>(card.t,w.t,static_cast<Wide>(w.b)-ch);
    return Placement{{static_cast<Coord>(x),static_cast<Coord>(y),static_cast<Coord>(x+cw),static_cast<Coord>(y+ch)},*best,true};
}
}
