// 输入是格子相对于网页视口的边界。只返回资源路径和 m，排除其他请求参数。
([left, top, right, bottom]) => {
    if (!/^weixin:\/\/resourceid\/SearchEmotion\/app\.html(?:[?#]|$)/i.test(location.href) ||
        document.visibilityState !== "visible") return "page";

    const x = (left + right) * innerWidth / 2;
    const y = (top + bottom) * innerHeight / 2;
    const hits = new Set(document.elementsFromPoint(x, y)
        .map(node => node.closest(".sticker-item")).filter(Boolean));
    if (hits.size !== 1) return "position";
    const [cell] = hits;
    const box = cell.getBoundingClientRect();
    if (Math.abs(box.left - left * innerWidth) > 3 ||
        Math.abs(box.right - right * innerWidth) > 3 ||
        Math.abs(box.top - top * innerHeight) > 3 ||
        Math.abs(box.bottom - bottom * innerHeight) > 3) return "position";

    const images = cell.querySelectorAll(".sticker-item-inner :is(.online-image, .client-image)");
    if (images.length !== 1 || images[0].classList.contains("placeholder")) return "loading";
    const css = getComputedStyle(images[0]).backgroundImage;
    const match = /^url\("([^"]+)"\)$/.exec(css);
    if (!match || !/^https?:\/\//i.test(match[1])) return "resource";
    const url = new URL(match[1]);
    if (url.host === "wxapp.tc.qq.com" && /^[a-f0-9]{32}$/i.test(url.searchParams.get("m")))
        return url.origin + url.pathname + "?m=" + url.searchParams.get("m");
    if (url.host === "mmbiz.qpic.cn" && url.pathname.startsWith("/mmemoticon/"))
        return url.origin + url.pathname;
    return "resource";
}
