// This file runs in the extension's isolated world. It reads rendered text only.
const InboxReader = (() => {
  const inbox = 'https://notice.chaoxing.com/pc/notice/myNotice';
  const clean = value => (value || '').replace(/\s+/g, ' ').trim();
  const textOf = el => clean(el?.innerText);
  const visible = el => !!el.getClientRects().length && getComputedStyle(el).visibility === 'visible';
  const linesOf = el => (el.innerText || '').split(/[\r\n\t]+/).map(clean).filter(Boolean);
  const datePattern = /(?:20\d{2}\s*[-/.年]\s*)?\d{1,2}\s*[-/.月]\s*\d{1,2}日?(?:\s*[（(]\s*(?:星期|周|礼拜)[一二三四五六日天]\s*[)）])?(?:\s+\d{1,2}:\d{2})?|(?:今天|昨天|前天)(?:\s*\d{1,2}:\d{2})?|\d{1,2}:\d{2}/;
  const dateLine = new RegExp('^(?:' + datePattern.source + ')$');
  const utility = /^(?:置顶|未读|已读|标为已读|标记已读|删除|转发|回复|详情|查看详情|收件箱|发件箱|草稿箱|已发送|通知|操作)$/;
  const knownRows = '[data-notice-id],[data-noticeid],[noticeid],.noticeItem,.notice-item,.notice_item,.noticeListItem,.notice-list-item,.notice_list_item';
  const listRows = '#noticeList > *,#notices > *,.noticeList > *,.notice-list > *,.notice_list > *,[role="listitem"],[role="row"],li,tr,article';
  const titleSelector = '[data-field="title"],.noticeTitle,.notice-title,.notice_title,.title,[class*="Title"],[class*="title"],h2,h3,h4,[role="heading"]';
  const timeSelector = 'time,.date,.time,[class*="Time"],[class*="time"],[class*="Date"],[class*="date"]';
  const senderSelector = '.sender,.author,.creator,[class*="sender"],[class*="creater"]';
  const bodySelector = '.summary,.preview,.digest,.abstract,.noticeContent,.notice-content,.notice_content';
  const firstText = (el, selector) => Array.from(el.querySelectorAll(selector)).filter(visible).map(textOf).find(Boolean) || '';
  const senderLine = /^发件人\s*[:：]/;
  const nativeId = /^notice_([a-f\d]{16,64}|\d{1,15})$/i;
  const detailHeading = /^(?:通知详情|通知内容|发送通知|新建通知|编辑通知|写通知|发通知)$/;
  function editingOrDetail(doc) {
    const dialog='[role="dialog"],dialog[open],[aria-modal="true"],[contenteditable="true"],textarea,input[type="password"],.layui-layer,.modal-dialog,.noticeDetail,.notice-detail,.notice_detail,iframe[title*="编辑"],iframe[id*="editor" i]';
    if (Array.from(doc.querySelectorAll(dialog)).some(visible)) return true;
    return Array.from(doc.querySelectorAll('h1,h2,[role="heading"],[aria-current="page"]')).some(el =>
      visible(el) && !el.closest('#datas,[data-notice-id],[noticeid]') && detailHeading.test(textOf(el)));
  }

  function otherFolder(doc) {
    const selectors = '[aria-selected="true"],[aria-current="page"],.active,.selected,.current,.cur,.on,h1,h2,[role="heading"]';
    return Array.from(doc.querySelectorAll(selectors)).some(el =>
      visible(el) && /^(?:发件箱|我发出的|已发送|草稿箱|回收站|垃圾箱|已删除|发通知|写通知)(?:\s*[（(]?\d+[）)]?)?$/.test(textOf(el)));
  }

  function parseRow(row, domId='') {
    if (!visible(row) || row.closest('nav,header,footer,aside,[role="navigation"]')) return null;
    if (domId && row.matches('li.dataBody_td.dataBody_item')) {
      const notice=Array.from(row.children).find(el=>el.matches('div.openNotice[role="link"]') && visible(el));
      if (!notice) return null;
      const title=firstText(notice,'a.notice_title');
      const time=firstText(notice,'span.notice_time');
      if (!title) return null;
      // The list exposes sender and action buttons alongside the title. The
      // article body is available in the detail page and isn't a list preview.
      return {identity:'notice:'+domId,title:title.slice(0,180),text:'',time:time.slice(0,80),url:inbox};
    }
    const lines = linesOf(row);
    if (!lines.length || lines.length > 22 || lines.join(' ').length > 3500) return null;
    const idElement=row.closest('[data-notice-id],[data-noticeid],[noticeid]');
    const noticeId = domId || ['data-notice-id','data-noticeid','noticeid']
      .map(key => idElement?.getAttribute(key)).find(value => value && /^[\w-]{1,100}$/.test(value));
    const sender = firstText(row, senderSelector);
    const timeField = firstText(row, timeSelector);
    // Real #datas rows may use anchors and spans without time/title classes.
    const leaves = domId ? Array.from(row.querySelectorAll('*')).filter(el=>!el.childElementCount && visible(el)).map(textOf).filter(Boolean) : [];
    const time = (timeField.match(datePattern) || [])[0] || lines.find(line => dateLine.test(line)) || leaves.find(value => dateLine.test(value)) || '';
    const titled = firstText(row, titleSelector);
    if (!time && !noticeId) return null;
    const meaningfulLine = line => !utility.test(line) && !senderLine.test(line) && !dateLine.test(line) && line!==sender && line!==timeField;
    const meaningful = lines.filter(meaningfulLine);
    const linkTitle = domId && Array.from(row.querySelectorAll('a,[role="link"]')).find(el=>
      visible(el) && !el.querySelector('a,[role="link"]') && linesOf(el).length===1 && meaningfulLine(textOf(el)));
    const title = (titled || (linkTitle && textOf(linkTitle)) || meaningful[0] || '').slice(0,180);
    if (!title || utility.test(title) || dateLine.test(title) || /^\d+$/.test(title)) return null;
    const summary = firstText(row, bodySelector) || (domId ? '' : meaningful.filter(line => line !== title).join(' '));
    const text = summary !== title ? summary.slice(0,900) : '';
    const identity = noticeId ? 'notice:' + noticeId : JSON.stringify([title, sender, text.slice(0,140)]);
    return {identity, title, text, time, url: inbox};
  }

  function read(doc) {
    if (editingOrDetail(doc)) return {items:[], status:'unsupported', detail:'当前显示编辑或详情区域，已暂停读取。'};
    if (otherFolder(doc)) return {items:[], status:'unsupported', detail:'当前显示其他文件夹，请切回收件箱。'};
    const container=doc.getElementById('datas');
    const scope=container || doc;
    const nativeRows=container ? Array.from(container.querySelectorAll('[id^="notice_"]')).filter(row=>nativeId.test(row.id)) : [];
    if (nativeRows.length) {
      const records=new Map();
      for (const row of nativeRows) {
        const record=parseRow(row,nativeId.exec(row.id)[1]);
        if (record) records.set(record.identity,record);
      }
      const items=[...records.values()].slice(0,100);
      return {items,status:items.length?'ok':'unsupported',detail:items.length?'已识别收件箱中显示的通知。':'等待显示收件箱列表。'};
    }
    const candidates = new Set(scope.querySelectorAll(knownRows + ',' + listRows));
    // Some page versions render div cards. Require one timestamp and a titled sibling
    // in a small container to avoid treating an entire panel as one message.
    const clocks=Array.from(scope.querySelectorAll(timeSelector)).filter(el=>visible(el) && dateLine.test(textOf(el)));
    for (const clock of clocks) {
      let parent=clock.parentElement;
      for (let depth=0; parent && depth<4; depth++,parent=parent.parentElement) {
        if (parent===scope || parent.matches('html,body,main,[role="main"]')) break;
        if (parent.querySelectorAll(timeSelector).length>1) break;
        if (firstText(parent,titleSelector)) { candidates.add(parent); break; }
      }
    }
    const ordered=[...candidates].sort((a,b)=>a===b?0:(a.compareDocumentPosition(b)&Node.DOCUMENT_POSITION_FOLLOWING?-1:1));
    // Prefer the innermost matching row over a parent container repeating it.
    const accepted = new Set();
    const results = new Map();
    for (const row of ordered.reverse()) {
      if (accepted.has(row)) continue;
      const item = parseRow(row);
      if (!item) continue;
      for (let parent=row.parentElement; parent; parent=parent.parentElement) accepted.add(parent);
      if (!results.has(item.identity)) results.set(item.identity,item);
    }
    const items = [...results.values()].reverse().slice(0,100);
    if (items.length) return {items, status:'ok', detail:'已识别当前页面中的通知。'};
    const empty = /^(?:暂无(?:任何)?(?:通知|数据|消息)(?:记录)?|没有(?:收到|找到)?(?:任何)?(?:相关)?(?:通知|消息)|收件箱为空)[。！!]?$/;
    if ((doc.body?.innerText || '').split(/\r?\n/).some(line => empty.test(clean(line)))) {
      return {items:[], status:'empty', detail:'页面显示收件箱为空。'};
    }
    return {items:[], status:'unsupported', detail:'页面尚未显示可识别的通知列表。请确认已登录并停留在收件箱。'};
  }

  function refreshReadiness(doc, href) {
    if (href !== inbox || doc.readyState !== 'complete') return '等待学习通收件箱首页加载完成。';
    const editor='[role="dialog"],dialog[open],[aria-modal="true"],[contenteditable="true"],[role="textbox"]:not(input),textarea,.layui-layer,.modal-dialog,.noticeDetail,.notice-detail,.notice_detail,iframe';
    if (Array.from(doc.querySelectorAll(editor)).some(visible)) return '当前页面包含弹窗、详情或编辑区域。';
    if (Array.from(doc.querySelectorAll('input:not([type]),input[type="text"],input[type="search"]'))
      .some(el=>visible(el) && (el.value.trim() || doc.activeElement===el))) return '收件箱正在输入或筛选内容。';
    const inboxTitle=/^(?:(?:我的|通知)?收件箱|我?收到的(?:通知)?)(?:\s*[（(]?\d+[）)]?)?$/;
    const marks='h1,h2,h3,[role="heading"],[aria-selected="true"],[aria-current="page"],.active,.selected,.current,.cur,.on';
    const receivedRows=Array.from(doc.querySelectorAll('#datas [id^="notice_"]')).some(row=>
      nativeId.test(row.id) && visible(row) && /发件人\s*[:：]/.test(textOf(row)));
    if (!receivedRows && !inboxTitle.test(clean(doc.title)) && !Array.from(doc.querySelectorAll(marks)).some(el=>visible(el) && inboxTitle.test(textOf(el)))) {
      return '尚未确认页面显示收件箱列表。';
    }
    const report=read(doc);
    if (report.status==='unsupported') return report.detail;
    return '';
  }
  return {read, inbox, refreshReadiness};
})();
