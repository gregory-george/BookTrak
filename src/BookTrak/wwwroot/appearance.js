// Theme switching, and the panels that take their background color from a book's cover.
window.bookTrakAppearance = (function () {
    // The server renders the saved theme; this only applies a change without a reload.
    function setTheme(theme) {
        document.documentElement.dataset.theme = theme;
    }

    function luminance(rgb) {
        const [r, g, b] = rgb.map(v => {
            v /= 255;
            return v <= 0.04045 ? v / 12.92 : ((v + 0.055) / 1.055) ** 2.4;
        });
        return 0.2126 * r + 0.7152 * g + 0.0722 * b;
    }

    // The cover's most prominent color, favouring vivid areas over white, black and grey ones.
    function dominantColor(img) {
        const canvas = document.createElement('canvas');
        canvas.width = 24;
        canvas.height = 36;
        const context = canvas.getContext('2d', { willReadFrequently: true });
        context.drawImage(img, 0, 0, canvas.width, canvas.height);
        const pixels = context.getImageData(0, 0, canvas.width, canvas.height).data;

        const buckets = new Map();
        for (let i = 0; i < pixels.length; i += 4) {
            const [r, g, b] = [pixels[i], pixels[i + 1], pixels[i + 2]];
            const max = Math.max(r, g, b);
            const chroma = max - Math.min(r, g, b);
            let hue = -1; // greys share one bucket
            if (chroma > 24) {
                const sector = max === r ? ((g - b) / chroma + 6) % 6
                    : max === g ? (b - r) / chroma + 2
                    : (r - g) / chroma + 4;
                hue = Math.floor(sector * 2);
            }

            const weight = 1 + chroma / 16;
            const bucket = buckets.get(hue) ?? { weight: 0, r: 0, g: 0, b: 0 };
            bucket.weight += weight;
            bucket.r += r * weight;
            bucket.g += g * weight;
            bucket.b += b * weight;
            buckets.set(hue, bucket);
        }

        const top = [...buckets.values()].reduce((a, b) => (b.weight > a.weight ? b : a));
        return [top.r / top.weight, top.g / top.weight, top.b / top.weight];
    }

    function tint(img) {
        const panel = img.closest('.tinted');
        if (!panel || !img.naturalWidth) {
            return;
        }

        let color = dominantColor(img);
        // White text sits on this, so darken until its contrast passes 5.5:1.
        while (1.05 / (luminance(color) + 0.05) < 5.5) {
            color = color.map(v => v * 0.94);
        }

        panel.style.setProperty('--tint', `rgb(${color.map(Math.round).join(' ')})`);
    }

    // Load events don't bubble, but they can be captured, which covers images Blazor adds later.
    document.addEventListener('load', e => {
        if (e.target instanceof HTMLImageElement && e.target.hasAttribute('data-tint')) {
            tint(e.target);
        }
    }, true);
    document.querySelectorAll('img[data-tint]').forEach(tint);

    return { setTheme };
})();
