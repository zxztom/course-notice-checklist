(function readMechanicsDetail(scope) {
  'use strict';
  const waiting = message => ({status: 'waiting', message});
  const allowed = /^https:\/\/(?:notice\.chaoxing\.com\/pc\/notice\/(?:[\w/-]+|\$[a-z0-9]+\$[a-f0-9-]+\/detail)|mooc1(?:-2)?\.chaoxing\.com\/(?:mooc-ans\/)?(?:mycourse|notice)\/[\w/-]+)$/i;
  const shared = new Set(['全班','本班','全体学生','本班全体学生','本课程全体学生','课程全体学生','本课程全部班级','全部班级']);
  const normalize = raw => (raw || '').normalize('NFKC').trim();
  const display = el => normalize(el?.innerText);
  const visible = el => el?.getClientRects().length && el.getClientRects()[0].height > 0 && el.ownerDocument.defaultView.getComputedStyle(el).visibility === 'visible';
  const one = values => {
    const clean = [...new Set(values.map(normalize).filter(Boolean))];
    return clean.length === 1 ? clean[0] : '';
  };
  const urlOf = view => view.location.origin + view.location.pathname;
  if (!navigator.onLine) return waiting('当前离线，保留上次导出的作业。');
  if (!allowed.test(urlOf(window))) return waiting('请在官方学习通登录，再打开这门力学课的通知详情。');

  const roots = '[data-view="notice-detail"],#noticeDetail,#notice_detail,.noticeDetail,.notice-detail,.notice_detail,.notice-details,.noticeDetail_detail';
  const bodies = '[data-field="notice-body"],[data-field="body"],.notice-content,.noticeContent,.notice_content,.notice_details_content,.notice-content-text';
  const frames = [...document.querySelectorAll('iframe[title*="详情"],iframe[id*="notice" i],iframe[src*="noticeDetail" i],iframe.iframeModeIframe')].filter(visible);
  const docs = [document];
  for (const frame of frames) {
    try {
      const doc = frame.contentDocument;
      if (doc && allowed.test(urlOf(doc.defaultView))) docs.push(doc);
    } catch { /* A different origin needs its own official page. */ }
  }

  function metadata(root, fields, labels) {
    const rejected = /(?:收件人名单|已读名单|未读名单)/;
    const values = [...root.querySelectorAll(fields)].filter(visible).map(display);
    const label = new RegExp(`^(?:${labels})\\s*[:：]\\s*(.*)$`);
    for (const el of root.querySelectorAll('header span,header p,.notice-header span,.notice-header p,.notice-meta span,.notice-meta p,.detail-meta span,.detail-meta p,.noticeInfo span,.noticeInfo p,dt,th,[data-label]')) {
      if (!visible(el) || el.closest(bodies) || rejected.test(display(el))) continue;
      const hit = label.exec(display(el));
      if (hit?.[1]) values.push(hit[1]);
      else if ((hit || new RegExp(`^(?:${labels})$`).test(display(el))) && el.matches('dt,th') && visible(el.nextElementSibling))
        values.push(display(el.nextElementSibling));
    }
    return one(values.map(value => value.replace(label, '$1')));
  }

  const details = docs.flatMap(doc => {
    const candidates = [...doc.querySelectorAll(roots)].filter(visible);
    if (!candidates.length && /(?:noticeDetail|viewNotice|lookNotice)$/i.test(doc.defaultView.location.pathname) &&
        /^(?:通知详情|通知内容)$/.test(display(doc.querySelector('h1,h2,[role="heading"]'))))
      candidates.push(doc.querySelector('main') || doc.body);
    return candidates.filter(root => !candidates.some(child => root !== child && root.contains(child)));
  });
  if (details.length !== 1) return waiting('请在学习通打开一条官方通知详情。当前列表标题不会生成作业。');
  const root = details[0];
  if ([...root.querySelectorAll('textarea,[contenteditable="true"],input[type="password"]')].some(visible))
    return waiting('当前详情可编辑或在验证中，原档案已保留。');

  // Read only the source header until this detail is identified as shared work.
  const teacher = metadata(root,'[data-field="teacher"],[data-field="sender"],[data-field="publisher"],.notice-sender,.noticeSender,.notice_sender,.notice-meta .sender,.noticeDetail_info .createName',
    '发件人|发送人|发布人|发布者|老师|教师|主讲教师');
  if (teacher !== normalize(scope.teacher)) return waiting('发件人与已核验的力学老师不符，未读取正文。');
  const displayedCourse = metadata(root,'[data-field="course"],[data-field="course-name"],.notice-course,.course-name',
    '课程|课程名|课程名称|所属课程');
  if (displayedCourse && displayedCourse !== normalize(scope.course)) return waiting('这条通知属于另一门课，未读取正文。');
  const title = one([...root.querySelectorAll('[data-field="title"],.notice_title,.notice-title,.noticeTitle,.noticeDetail_head #title,h1,h2,h3')]
    .filter(el => visible(el) && !el.closest(bodies)).map(display).filter(text => !/^(?:通知详情|通知内容|发布通知)$/.test(text)));
  if (!title || !/(作业|习题)/.test(title) || /成绩|批阅|批改|打回|评语|个人|补交给|请个别/.test(title))
    return waiting('当前详情未确认是班级共同作业，未读取正文。');
  const dateField = metadata(root,'[data-field="published"],[data-field="published-at"],[data-field="time"],.notice_time,.notice-time,.noticeTime,time,.noticeDetail_info .createTime',
    '发布时间|发送时间|发件时间|日期');
  const audience = metadata(root,'[data-field="audience"],[data-field="scope"],.notice-scope',
    '通知范围|发布范围|适用范围|范围');
  if (audience && !shared.has(audience)) return waiting('通知范围没有确认为全班，未读取正文。');
  const view = root.ownerDocument.defaultView;
  const courseHeader = [...root.ownerDocument.querySelectorAll('[data-field="official-course-name"],header .course-name,.course-header h1,.course-header h2')]
    .filter(el => visible(el) && !el.closest(roots)).map(display);
  const courseContext = /^mooc1(?:-2)?\.chaoxing\.com$/i.test(view.location.hostname) &&
    one(courseHeader) === normalize(scope.course);
  const type = metadata(root,'[data-field="notice-type"],[data-field="type"],.notice-type','通知类型|消息类型|类型');
  const provedCourse = (displayedCourse === normalize(scope.course) && shared.has(audience)) ||
    (courseContext && (shared.has(audience) || /^(?:课程通知|课程公告)$/.test(type)));
  const found = scope.verified.find(known => normalize(known.title) === title);
  if (!provedCourse && !found) return waiting('新作业请从官方力学课程通知页打开，当前详情未确认课程与班级范围。');
  // Official inbox details can omit the year. Only restore the full date when
  // it already belongs to a verified assignment and its visible clock agrees.
  const knownClock = found?.published?.slice(5, 16).replace('T',' ');
  const published = knownClock === dateField ? found.published : dateField;
  if (!/20\d{2}[-年/.]\d{1,2}[-月/.]\d{1,2}/.test(published))
    return waiting('详情缺少可核对的完整发布日期，原档案已保留。');
  const containers = [...root.querySelectorAll(bodies)].filter(visible);
  const body = one(containers.filter(el => !containers.some(child => el !== child && el.contains(child))).map(display));
  if (!body || body.length > 9000) return waiting('详情正文未加载，或正文格式待核验。');
  const identity = root.getAttribute('data-notice-id') || root.getAttribute('noticeid') || '';
  const source = /^\/pc\/notice\/\$[a-z0-9]+\$[a-f0-9-]+\/detail$/i.test(view.location.pathname)
    ? view.location.origin + '/pc/notice/myNotice' : urlOf(view);
  return {status:'candidate',online:true,url:source,teacher,title,body,published,
    course:provedCourse ? normalize(scope.course) : '',audience:provedCourse ? (audience || '全班') : '',
    identity:/^[a-z0-9_:-]{1,150}$/i.test(identity) ? identity : '',proof:provedCourse ? 'course' : 'baseline'};
})
