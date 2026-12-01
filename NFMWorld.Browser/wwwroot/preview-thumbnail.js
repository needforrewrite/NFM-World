function layoutBounds(polygons) {
    let left = Infinity, top = Infinity, right = -Infinity, bottom = -Infinity;
    for (const polygon of polygons) {
        for (let i = 1; i < polygon.length; i += 2) {
            left = Math.min(left, polygon[i]);
            right = Math.max(right, polygon[i]);
            top = Math.min(top, polygon[i + 1]);
            bottom = Math.max(bottom, polygon[i + 1]);
        }
    }

    return { left, top, width: right - left, height: bottom - top };
}

function paintLayout(map, polygons, { left, top }, scale, x, y, seamWidth) {
    map.lineWidth = seamWidth;
    for (const [color, ax, ay, bx, by, cx, cy] of polygons) {
        map.beginPath();
        map.moveTo(x + (ax - left) * scale, y + (ay - top) * scale);
        map.lineTo(x + (bx - left) * scale, y + (by - top) * scale);
        map.lineTo(x + (cx - left) * scale, y + (cy - top) * scale);
        map.closePath();
        map.fillStyle = '#' + color.toString(16).padStart(6, '0');
        map.strokeStyle = map.fillStyle;
        map.stroke();
        map.fill();
    }
}

function drawLayout(ctx, polygons) {
    if (!polygons.length) return;

    const bounds = layoutBounds(polygons);
    const { width, height } = bounds;
    const scale = Math.min(232 / Math.max(1, width), 308 / Math.max(1, height));
    const x = 502 - width * scale / 2;
    const y = 180 - height * scale / 2;
    const layout = document.createElement('canvas');
    layout.width = 640;
    layout.height = 360;
    paintLayout(layout.getContext('2d'), polygons, bounds, scale, x, y, 0.6);

    const outline = document.createElement('canvas');
    outline.width = layout.width;
    outline.height = layout.height;
    const mask = outline.getContext('2d');
    mask.drawImage(layout, 0, 0);
    mask.globalCompositeOperation = 'source-in';
    mask.fillStyle = '#080d18';
    mask.fillRect(0, 0, outline.width, outline.height);
    for (const [dx, dy] of [[-2, 0], [2, 0], [0, -2], [0, 2]]) {
        ctx.drawImage(outline, dx, dy);
    }
    ctx.drawImage(layout, 0, 0);
}

export async function captureThumbnail(canvas, getLayout) {
    const output = document.createElement('canvas');
    output.width = 640;
    output.height = 360;
    const ctx = output.getContext('2d');
    ctx.drawImage(canvas, 0, 0, output.width, output.height);
    drawLayout(ctx, JSON.parse(getLayout()));
    return new Promise(resolve => output.toBlob(resolve, 'image/webp', 0.9));
}

function editorLayout(polygons, isolated) {
    const map = document.createElement('canvas');
    if (!isolated) {
        map.width = 1280;
        map.height = 720;
        const ctx = map.getContext('2d');
        ctx.scale(2, 2);
        drawLayout(ctx, polygons);
        return map;
    }

    if (!polygons.length) return null;

    const bounds = layoutBounds(polygons);
    const span = Math.max(bounds.width, bounds.height);
    if (!(span > 0) || !Number.isFinite(span)) return null;

    const padding = 3;
    const resolution = 2048;
    const scale = (resolution - padding * 2) / span;
    map.width = Math.min(resolution, Math.max(1, Math.ceil(bounds.width * scale)) + padding * 2);
    map.height = Math.min(resolution, Math.max(1, Math.ceil(bounds.height * scale)) + padding * 2);
    paintLayout(map.getContext('2d'), polygons, bounds, scale, padding, padding, 2);
    return map;
}

export async function captureEditorThumbnail(canvas, getLayout, isolated) {
    const scene = document.createElement('canvas');
    scene.width = 1280;
    scene.height = 720;
    scene.getContext('2d', { alpha: false }).drawImage(canvas, 0, 0, scene.width, scene.height);

    const map = editorLayout(JSON.parse(getLayout()), isolated);
    const [image, layout] = await Promise.all([
        new Promise(resolve => scene.toBlob(resolve, 'image/webp', 0.96)),
        map && new Promise(resolve => map.toBlob(resolve))
    ]);
    return { image, layout, layoutFormat: isolated ? 'isolated' : undefined };
}
