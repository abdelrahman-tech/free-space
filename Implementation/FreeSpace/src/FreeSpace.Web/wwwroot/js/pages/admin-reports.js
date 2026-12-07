import { h, mount } from '../core/dom.js';
import { formatDate, formatDateTime, formatDuration, formatSignedDuration, percent } from '../core/format.js';
import {
  aggregateByRoom, defaultReportRange, sortEntries, totalsOf, utilizationOf,
} from '../core/report-model.js';
import { Permission } from '../core/session.js';
import { validateReportRange } from '../core/validate.js';
import { endpoints, startPage } from '../layout.js';
import {
  button, describeError, emptyState, formBanner, notice, pill, showClientErrors, showServerError, textField, toast, withBusy, tableHead,
} from '../ui.js';

const DAILY_ROWS_SHOWN = 400;
const HISTORY_LENGTH = 10;

const meter = (rate) => h('div', { class: 'meter', role: 'img', aria: { label: rate === null ? 'No schedule' : `${percent(rate)} used` } },
  h('span', { vars: { '--used': rate === null ? 0 : Math.min(100, Math.round(rate * 100)) } }));

function kpi(label, value, extra) {
  return h('div', { class: 'card summary-tile' }, h('span', { class: 'summary-number' }, value), h('span', { class: 'summary-label' }, label), extra ?? null);
}

function renderReport(report, roomCodeById) {
  const totals = totalsOf(report.entries);
  const rate = utilizationOf(totals.scheduledMinutes, totals.actualMinutes);
  const rows = aggregateByRoom(report.entries, roomCodeById);
  const daily = sortEntries(report.entries, roomCodeById);

  const roomTable = rows.length === 0
    ? emptyState('No room activity', 'Nothing was scheduled or used in this period.')
    : h('div', { class: 'table-wrap' }, h('table', { class: 'table-stack' },
      tableHead(['Room', 'Scheduled', 'Used', 'Difference', 'Utilisation'], { numeric: ['Scheduled', 'Used', 'Difference'] }),
      h('tbody', null, rows.map((row) => h('tr', null,
        h('td', { class: 'nobreak', dataset: { label: 'Room' } }, h('strong', null, row.roomCode)),
        h('td', { class: 'num', dataset: { label: 'Scheduled' } }, formatDuration(row.scheduledMinutes)),
        h('td', { class: 'num', dataset: { label: 'Used' } }, formatDuration(row.actualMinutes)),
        h('td', { class: 'num', dataset: { label: 'Difference' } }, formatSignedDuration(row.varianceMinutes)),
        h('td', { dataset: { label: 'Utilisation' } }, h('div', { class: 'cluster' }, meter(row.utilization), h('span', { class: 'mono' }, row.utilization === null ? '–' : percent(row.utilization)))))))));

  const dailyTable = h('div', { class: 'table-wrap' }, h('table', { class: 'table-stack' },
    tableHead(['Date', 'Room', 'Scheduled', 'Used', 'Difference'], { numeric: ['Scheduled', 'Used', 'Difference'] }),
    h('tbody', null, daily.slice(0, DAILY_ROWS_SHOWN).map((entry) => h('tr', null,
      h('td', { dataset: { label: 'Date' } }, formatDate(entry.date)),
      h('td', { class: 'nobreak', dataset: { label: 'Room' } }, roomCodeById.get(entry.roomId) ?? 'Removed room'),
      h('td', { class: 'num', dataset: { label: 'Scheduled' } }, formatDuration(entry.scheduledMinutes)),
      h('td', { class: 'num', dataset: { label: 'Used' } }, formatDuration(entry.actualMinutes)),
      h('td', { class: 'num', dataset: { label: 'Difference' } }, formatSignedDuration(entry.actualMinutes - entry.scheduledMinutes)))))));

  return h('section', { class: 'stack-large', id: 'report-result', aria: { label: 'Report' } },
    h('div', { class: 'stack' },
      h('h2', null, `${formatDate(report.periodStart)} to ${formatDate(report.periodEnd)}`),
      h('p', { class: 'muted' }, `Generated ${formatDateTime(report.generatedAt)}`)),
    h('div', { class: 'kpi-grid' },
      kpi('Scheduled', formatDuration(totals.scheduledMinutes)),
      kpi('Actually used', formatDuration(totals.actualMinutes)),
      kpi('Utilisation', rate === null ? '–' : percent(rate), meter(rate)),
      kpi('Difference', formatSignedDuration(totals.varianceMinutes))),
    h('div', { class: 'stack' }, h('h3', null, 'By room'), roomTable),
    daily.length === 0 ? null : h('details', { class: 'card' },
      h('summary', null, `Daily detail (${daily.length} ${daily.length === 1 ? 'row' : 'rows'})`),
      daily.length > DAILY_ROWS_SHOWN ? notice('warning', null, `Showing the first ${DAILY_ROWS_SHOWN} rows of ${daily.length}.`) : null,
      dailyTable));
}

startPage({
  title: 'Reports',
  permission: Permission.viewReports,
  async render({ main }) {
    let roomCodeById = new Map();
    try {
      roomCodeById = new Map((await endpoints.rooms.list()).map((room) => [room.id, room.code]));
    } catch { /* without VIEW_ROOMS the report still works; rooms are then labelled "Removed room" */ }

    const range = defaultReportRange();
    const from = textField({ label: 'From', name: 'from', type: 'date', value: range.from, required: true });
    const to = textField({ label: 'To', name: 'to', type: 'date', value: range.to, required: true, hint: 'A report can cover up to 366 days.' });
    const banner = formBanner();
    const generate = h('button', { type: 'submit', class: 'btn btn-primary' }, 'Generate report');
    const resultHost = h('div');
    const historyHost = h('div');

    async function showReport(report) {
      mount(resultHost, renderReport(report, roomCodeById));
      resultHost.scrollIntoView({ behavior: 'smooth', block: 'start' });
    }

    async function loadHistory() {
      const reports = await endpoints.reports.list(HISTORY_LENGTH);
      if (reports.length === 0) { mount(historyHost, emptyState('No reports yet', 'Generate the first one above.')); return; }
      mount(historyHost, h('div', { class: 'table-wrap' }, h('table', { class: 'table-stack' },
        tableHead(['Period', 'Generated', 'Scheduled', 'Used', 'Utilisation', 'Open'], { numeric: ['Scheduled', 'Used', 'Utilisation'], hidden: ['Open'] }),
        h('tbody', null, reports.map((summary) => {
          const open = button({ label: 'View', small: true });
          open.addEventListener('click', () => withBusy(open, async () => {
            try { await showReport(await endpoints.reports.get(summary.id)); } catch (error) { toast(describeError(error), 'error'); }
          }));
          return h('tr', null,
            h('td', { dataset: { label: 'Period' } }, `${formatDate(summary.periodStart)} to ${formatDate(summary.periodEnd)}`),
            h('td', { dataset: { label: 'Generated' } }, formatDateTime(summary.generatedAt)),
            h('td', { class: 'num', dataset: { label: 'Scheduled' } }, formatDuration(summary.totalScheduledMinutes)),
            h('td', { class: 'num', dataset: { label: 'Used' } }, formatDuration(summary.totalActualMinutes)),
            h('td', { class: 'num', dataset: { label: 'Utilisation' } }, summary.totalScheduledMinutes > 0 ? percent(summary.utilizationRate) : '–'),
            h('td', { class: 'actions' }, open));
        })))));
    }

    async function onSubmit(event) {
      event.preventDefault();
      banner.hide();
      if (!showClientErrors(validateReportRange({ from: from.value, to: to.value }), { from, to })) return;
      await withBusy(generate, async () => {
        try {
          await showReport(await endpoints.reports.generate({ from: from.value, to: to.value }));
          await loadHistory();
        } catch (error) {
          if (!error.isUnauthorized) showServerError(error, { from, to }, banner);
        }
      });
    }

    mount(main,
      h('div', { class: 'page-head' }, h('div', null, h('h1', null, 'Reports'), h('p', { class: 'muted' }, 'How much of the scheduled room time was actually used.'))),
      h('section', { class: 'card stack', aria: { label: 'Generate a report' } },
        h('h2', null, 'Generate a report'),
        h('form', { class: 'stack', novalidate: true, on: { submit: onSubmit } },
          banner.element, h('div', { class: 'form-grid' }, from.element, to.element), h('div', { class: 'form-actions' }, generate))),
      resultHost,
      h('section', { class: 'stack', aria: { label: 'Earlier reports' } }, h('h2', null, 'Earlier reports'), historyHost));
    await loadHistory();
  },
});
