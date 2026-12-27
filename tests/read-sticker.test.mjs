import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import { test } from "node:test";
import vm from "node:vm";

const source = readFileSync(new URL("./RightClick/ReadSticker.js", import.meta.url), "utf8");
const page = "weixin://resourceid/SearchEmotion/app.html?version=1#home";
const resource = "http://wxapp.tc.qq.com/270/20304/stodownload?m=0123456789abcdef0123456789abcdef";

function read({ href = page, css = 'url("' + resource + '&filekey=dummy")',
                visible = true, left = 80, loading = false, images = 1, overlap = false } = {}) {
    const image = { classList: { contains: () => loading } };
    const cell = {
        getBoundingClientRect: () => ({ left, top: 80, right: 160, bottom: 160 }),
        querySelectorAll(selector) {
            assert.ok(selector.includes(".sticker-item-inner"));
            return Array(images).fill(image);
        }
    };
    const context = {
        URL, innerWidth: 400, innerHeight: 400, location: { href },
        document: {
            visibilityState: visible ? "visible" : "hidden",
            elementsFromPoint(x, y) {
                assert.ok(Math.abs(x - 120) < 0.01 && Math.abs(y - 120) < 0.01);
                return [{ closest: () => cell }, { closest: () => overlap ? {} : cell }];
            }
        },
        getComputedStyle(node) {
            assert.equal(node, image);
            return { backgroundImage: css };
        }
    };
    return vm.runInNewContext("(" + source + ")([0.2,0.2,0.4,0.4])", context);
}

test("同格遮罩去重，保留 MD5 并丢弃其他参数", () => assert.equal(read(), resource));
test("CDN 标识保留大小写", () => {
    const path = "https://mmbiz.qpic.cn/mmemoticon/AbC_1/0";
    assert.equal(read({ css: 'url("' + path + '?x=1")' }), path);
});
test("页面切换或隐藏后拒绝读取", () => {
    assert.equal(read({ href: page.replace("app.html", "app.html.fake") }), "page");
    assert.equal(read({ visible: false }), "page");
});
test("移动或两个格子重叠时拒绝取图", () => {
    assert.equal(read({ left: 90 }), "position");
    assert.equal(read({ overlap: true }), "position");
});
test("加载中、图片缺失或多个候选均无法取图", () => {
    for (const opts of [{ loading: true }, { images: 0 }, { images: 2 }])
        assert.equal(read(opts), "loading");
});
test("忽略其他来源和多层背景", () => {
    for (const css of ['url("blob:example")', 'url("https://other.example/")',
        'url("' + resource + '"), url("' + resource + '")'])
        assert.equal(read({ css }), "resource");
});
