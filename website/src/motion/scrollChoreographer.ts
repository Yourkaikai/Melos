interface ScrollState {
  progress: number;
  scrollY: number;
  activeChapter: string;
}

type ScrollListener = (state: ScrollState) => void;

class ScrollChoreographer {
  private listeners = new Set<ScrollListener>();
  private stages: { id: string; top: number }[] = [];
  private frame = 0;
  private viewHeight = 0;
  private maxScroll = 1;
  private observer: ResizeObserver | null = null;

  private state: ScrollState = {
    progress: 0,
    scrollY: 0,
    activeChapter: 'top',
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
    this.stages = Array.from(document.querySelectorAll<HTMLElement>('[data-scroll-stage]'), (element) => ({
      id: element.id,
      top: element.getBoundingClientRect().top + scrollY,
    }));
    this.schedule();
  };

  private schedule = () => {
    if (this.frame) return;
    this.frame = requestAnimationFrame(() => {
      this.frame = 0;
      const y = window.scrollY;
      const focusLine = y + this.viewHeight * 0.38;
      let activeChapter = 'top';
      for (const stage of this.stages) {
        if (focusLine >= stage.top) activeChapter = stage.id;
      }
      this.state = {
        progress: Math.max(0, Math.min(y / this.maxScroll, 1)),
        scrollY: y,
        activeChapter,
      };
      this.listeners.forEach((listener) => listener(this.state));
    });
  };
}

export const scrollChoreographer = new ScrollChoreographer();
