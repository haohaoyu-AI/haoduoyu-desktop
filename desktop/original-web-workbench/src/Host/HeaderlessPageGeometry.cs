namespace Haoduoyu.OriginalUi;

internal static class HeaderlessPageGeometry
{
    // Read-only DOM measurement. No listeners, globals, storage, network or native bridge.
    // Text contents never leave the page; only viewport geometry is returned.
    internal const string Read = """
        (hostWidth => {
          const width = innerWidth, height = innerHeight, rects = [];
          if (!(width > 0 && height > 0) || visualViewport &&
              (visualViewport.offsetLeft !== 0 || visualViewport.offsetTop !== 0 || visualViewport.scale !== 1)) return null;
          if (!(hostWidth > 0 && Number.isFinite(hostWidth))) return null;
          const limit = Math.min(height, 40 * width / hostWidth);
          const add = r => {
            if (r.width > 0 && r.height > 0 && r.bottom > 0 && r.top < limit && r.right > 0 && r.left < width)
              rects.push([r.left, r.top, r.width, r.height]);
          };
          // A non-overlay scrollbar is outside the DOM but accepts page input.
          const contentWidth = document.documentElement.clientWidth;
          if (contentWidth > 0 && contentWidth < width) rects.push([contentWidth, 0, width - contentWidth, limit]);
          const walker = document.createTreeWalker(document.body, NodeFilter.SHOW_ELEMENT);
          let element, count = 0, drawerLeft = null;
          while (element = walker.nextNode()) {
            if (++count > 12000 || rects.length > 2048) return null;
            const bounds = element.getBoundingClientRect();
            if (bounds.bottom <= 0 || bounds.top >= limit || bounds.right <= 0 || bounds.left >= width) continue;
            const style = getComputedStyle(element);
            if (style.display === 'none' || style.visibility !== 'visible' || Number(style.opacity) === 0) continue;
            if (element.matches('.review-drawer[role="dialog"]') && Math.abs(bounds.top) <= 1 &&
                bounds.left >= 0 && bounds.right >= width - 1 && bounds.width > 24)
              drawerLeft = bounds.left;
            // The main landmark is a focus destination for the skip link. Its entire
            // box is not a control; its descendants and text are still measured.
            if (element.matches('a,button,input,select,textarea,summary,label,iframe,img,svg,canvas,video,audio,[tabindex]:not(main#main[tabindex="-1"]),[contenteditable="true"],[role="button"],[role="dialog"],[aria-modal="true"]') ||
                style.cursor === 'pointer' || style.backgroundImage !== 'none') {
              add(bounds); continue;
            }
            for (const node of element.childNodes) {
              if (node.nodeType !== Node.TEXT_NODE || !node.textContent.trim()) continue;
              const range = document.createRange(); range.selectNodeContents(node);
              for (const r of range.getClientRects()) add(r);
              range.detach();
            }
            for (const pseudo of ['::before', '::after']) {
              const p = getComputedStyle(element, pseudo);
              if (p.content && p.content !== 'none' && p.content !== 'normal' && p.content !== '""') add(bounds);
            }
          }
          return rects.length > 2048 ? null : { width, height, rects, drawerLeft };
        })
        """;
}
