import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { runInNewContext } from 'node:vm';

const app = resolve(process.argv[2]);
const scope = readFileSync(resolve(app, 'course.json'), 'utf8');
const script = readFileSync(resolve(app, 'detail.js'), 'utf8') + '(' + scope + ')';
const url = new URL('https://notice.chaoxing.com/pc/notice/myNotice');

function probe({ online = true, details = true, inbox = false, teacher = '史哲雨',
  course = '力学（荣誉课程）', audience = '本班全体学生', title = '第17次作业',
  published = '2026年12月17日 08:00', body = '题号：7-50、7-51\n截止时间：2026年12月20日 19:00' } = {}) {
  let reads = 0;
  const window = { location: url, getComputedStyle: () => ({ visibility: 'visible' }) };
  const detailWindow = inbox ? { ...window, location: new URL(
    '/pc/notice/$CACG$01234567-89ab-cdef-0123-456789abcdef/detail',url
  ) } : window;
  const element = text => ({
    get innerText() { return typeof text === 'function' ? text() : text; },
    getClientRects: () => [{ height: 20 }],
    ownerDocument: { defaultView: window },
    closest: () => null,
    contains: () => false
  });
  const root = {
    ...element(''),
    getAttribute: name => name === 'data-notice-id' ? 'simulated-notice-17' : null,
    querySelectorAll(selector) {
      if (inbox) {
        if (selector.includes('.noticeDetail_info .createName')) return [element(teacher)];
        if (selector.includes('.noticeDetail_head #title')) return [element(title)];
        if (selector.includes('.noticeDetail_info .createTime')) return [element(published)];
        if (selector.includes('.noticeContent')) return [element(() => { reads++; return body; })];
        return [];
      }
      if (selector.startsWith('[data-field="teacher"]')) return [element(teacher)];
      if (selector.startsWith('[data-field="course"]')) return [element(course)];
      if (selector.startsWith('[data-field="title"]')) return [element(title)];
      if (selector.startsWith('[data-field="published"]')) return [element(published)];
      if (selector.startsWith('[data-field="audience"]')) return [element(audience)];
      if (selector.startsWith('[data-field="notice-body"]')) return [element(() => { reads++; return body; })];
      return [];
    }
  };
  const detailDocument = {
    querySelectorAll: selector => details && (inbox ? selector.includes('.noticeDetail_detail') :
      selector.startsWith('[data-view="notice-detail"]')) ? [root] : [],
    defaultView: detailWindow
  };
  const document = inbox ? {
    querySelectorAll: selector => selector.includes('iframe.iframeModeIframe') ?
      [{ ...element(''), contentDocument: detailDocument }] : [],
    defaultView: window
  } : detailDocument;
  root.ownerDocument = detailDocument;
  const result = runInNewContext(script, { window, document, navigator: { onLine: online } });
  return { result, reads };
}

for (const caseData of [
  { online: false }, { details: false }, { teacher: '模拟的其他教师' },
  { course: '模拟的其他课程' }, { audience: '个别学生' }, { course: '', audience: '' },
  { title: '个人成绩反馈' }, { published: '' }
]) {
  const { result, reads } = probe(caseData);
  assert.equal(result.status, 'waiting');
  assert.equal(reads, 0);
}
const baseline = probe({ inbox: true, course: '', audience: '', title: '第16次作业（12.07）',
  published: '12-06 17:04', body: '7-1, 7-14, 7-15, 7-57' });
assert.equal(baseline.result.proof, 'baseline');
assert.equal(baseline.result.published, '2026-12-06T17:04:00+08:00');
assert.equal(baseline.result.url, url.href);
assert.equal(baseline.reads, 1);
const fresh = probe();
assert.equal(fresh.result.proof, 'course');
assert.equal(fresh.reads, 1);
process.stdout.write(JSON.stringify(fresh.result));
