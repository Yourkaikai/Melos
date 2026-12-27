interface ScrollState {
  progress: number;
  scrollY: number;
  activeChapter: string;
  headerChapter: string;
  dockChapter: string;
}

type ScrollListener = (state: ScrollState) => void;

class ScrollChoreographer {
  private listeners = new Set<ScrollListener>();
  private stages: { id: string; top: number; toneAt: number; headerAt: number }[] = [];
  private frame = 0;
  private lastScroll = -Infinity;

  // Let a wheel gesture finish scrolling even if a volume control slides under it.
  public get scrolling() {
    return performance.now() - this.lastScroll < 420;
  }

  private viewHeight = 0;
  private maxScroll = 1;
  private observer: ResizeObserver | null = null;

  private state: ScrollState = {
    progress: 0,
    scrollY: 0,
    activeChapter: 'top',
    headerChapter: 'top',
    dockChapter: 'top',
  };

  public init() {
    this.observer = new ResizeObserver(this.measure);
    this.observer.observe(document.body);
    document.querySelectorAll('[data-scroll-stage]').forEach((section) => this.observer?.observe(section));
    window.addEventListener('scroll', this.schedule, { passive: true });
    window.addEventListener('resize', this.measure, { passive: true });
    this.measure();
  }

  public destroy() {
    this.observer?.disconnect();
    this.observer = null;
    window.removeEventListener('scroll', this.schedule);
    window.removeEventListener('resize', this.measure);
    cancelAnimationFrame(this.frame);
    this.frame = 0;
  }

  public subscribe(listener: ScrollListener): () => void {
    this.listeners.add(listener);
    listener(this.state);
    return () => this.listeners.delete(listener);
  }

  private measure = () => {
    this.viewHeight = window.innerHeight;
    this.maxScroll = Math.max(1, document.documentElement.scrollHeight - this.viewHeight);
    const scrollY = window.scrollY;
    const padding = parseFloat(getComputedStyle(document.documentElement).scrollPaddingTop) || 0;
    this.stages = Array.from(document.querySelectorAll<HTMLElement>('[data-scroll-stage]'), (element) => {
      const { top, height } = element.getBoundingClientRect();
      const start = top + scrollY;
      // The surface goes dark halfway through the volume demonstration.
      const toneAt = element.id === 'water-studio' ? start + height * .48 : start;
      const margin = parseFloat(getComputedStyle(element).scrollMarginTop) || 0;
      const headerAt = toneAt - (element.id === 'water-studio' ? 32 : padding + margin);
      return { id: element.id, top: start, toneAt, headerAt };
    });
    this.schedule();
  };

  private schedule = () => {
    if (this.frame) return;
    this.frame = requestAnimationFrame(() => {
      this.frame = 0;
      const y = window.scrollY;
      if (y !== this.state.scrollY) this.lastScroll = performance.now();
      const focusLine = y + this.viewHeight * .38;
      let activeChapter = 'top';
      let headerChapter = 'top';
      let dockChapter = 'top';
      for (const stage of this.stages) {
        if (focusLine >= stage.top) activeChapter = stage.id;
        if (y + 1 >= stage.headerAt) headerChapter = stage.id;
        if (y + this.viewHeight - 32 >= stage.toneAt) dockChapter = stage.id;
      }
      this.state = {
        progress: Math.max(0, Math.min(y / this.maxScroll, 1)),
        scrollY: y,
        activeChapter,
        headerChapter,
        dockChapter,
      };
      this.listeners.forEach((listener) => listener(this.state));
    });
  };
}

export const scrollChoreographer = new ScrollChoreographer();
