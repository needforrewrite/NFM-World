function drawLayout(ctx, polygons) {
    if (!polygons.length) return;

    let left = Infinity, top = Infinity, right = -Infinity, bottom = -Infinity;
    for (const polygon of polygons) {
        for (let i = 1; i < polygon.length; i += 2) {
            left = Math.min(left, polygon[i]);
            right = Math.max(right, polygon[i]);
            top = Math.min(top, polygon[i + 1]);
            bottom = Math.max(bottom, polygon[i + 1]);
        }
    }

    const width = right - left;
    const height = bottom - top;
    const scale = Math.min(232 / Math.max(1, width), 308 / Math.max(1, height));
    const x = 502 - width * scale / 2;
    const y = 180 - height * scale / 2;
    const layout = document.createElement('canvas');
    layout.width = 640;
    layout.height = 360;
    const map = layout.getContext('2d');

    for (const [color, ax, ay, bx, by, cx, cy] of polygons) {
        map.beginPath();
        map.moveTo(x + (ax - left) * scale, y + (ay - top) * scale);
        map.lineTo(x + (bx - left) * scale, y + (by - top) * scale);
        map.lineTo(x + (cx - left) * scale, y + (cy - top) * scale);
        map.closePath();
        map.fillStyle = '#' + color.toString(16).padStart(6, '0');
        map.strokeStyle = map.fillStyle;
        map.lineWidth = 0.6;
        map.stroke();
        map.fill();
    }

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

export async function captureEditorThumbnail(canvas, getLayout) {
    const scene = document.createElement('canvas');
    scene.width = 1280;
    scene.height = 720;
    scene.getContext('2d', { alpha: false }).drawImage(canvas, 0, 0, scene.width, scene.height);

    const map = document.createElement('canvas');
    map.width = scene.width;
    map.height = scene.height;
    const ctx = map.getContext('2d');
    ctx.scale(2, 2);
    drawLayout(ctx, JSON.parse(getLayout()));

    const [image, layout] = await Promise.all([
        new Promise(resolve => scene.toBlob(resolve, 'image/webp', 0.96)),
        new Promise(resolve => map.toBlob(resolve))
    ]);
    return { image, layout };
}
