#!/usr/bin/env python3
"""Builds docs/Free-Space-User-Manual.pdf from docs/manual/{body.html,manual.css} with headless Chromium (Playwright).
Two passes: the first renders the PDF to find on which page each heading falls, the second renders it again with those page numbers in the contents."""
import re, pathlib, subprocess, sys
from playwright.sync_api import sync_playwright
import pdfplumber
from pypdf import PdfReader, PdfWriter
from reportlab.pdfgen import canvas
from reportlab.lib.pagesizes import A4

root = pathlib.Path(__file__).resolve().parent.parent
manual = root / "docs" / "manual"
output = root / "docs" / "Free-Space-User-Manual.pdf"
body = (manual / "body.html").read_text(encoding="utf-8")
logo = (root / "src/FreeSpace.Web/wwwroot/img/logo.svg").read_text(encoding="utf-8")

chapters = re.findall(r'<h1 class="chapter[^"]*" id="(ch\d+)"><span class="num">([^<]+)</span>([^<]+)</h1>', body)
sections = re.findall(r'<h1 class="chapter[^"]*" id="(ch\d+)">|<h2>([^<]+)</h2>', body)

def contents(pages):
    items, current = [], None
    for chapter_id, number, title in chapters:
        items.append(f'<li><span class="n">{number}</span><a href="#{chapter_id}">{title}</a><span class="p">{pages.get(title, "")}</span></li>')
    return '<ul class="toc">' + "".join(items) + "</ul>"

def page_html(pages):
    cover = f'''<section class="cover"><div class="mark">{logo}<span>Free Space</span></div>
<div><h1>User Manual</h1><p class="sub">Real-time lecture-hall and lab availability: how to use it, how to run it, how to find your way around the code and the documents.</p></div>
<div class="meta"><span>For users, administrators and developers</span><span>.NET 10 · PostgreSQL 18</span></div></section>'''
    toc = f'<h1 class="chapter first" style="page-break-before:auto">Contents</h1>{contents(pages)}'
    content = body.replace('class="chapter first"', 'class="chapter"', 1)
    head = f'<!doctype html><html lang="en"><head><meta charset="utf-8"><title>Free Space User Manual</title><style>{(manual/"manual.css").read_text(encoding="utf-8")}</style></head>'
    return head + f'<body>{cover}</body></html>', head + f'<body>{toc}{content}</body></html>'

footer = '<div style="width:100%;font-family:sans-serif;font-size:8px;color:#6f5045;padding:0 18mm;display:flex;justify-content:space-between"><span>Free Space &middot; User Manual</span><span><span class="pageNumber"></span> / <span class="totalPages"></span></span></div>'

def pdf_of(html, path, with_footer):
    html_path = manual / "_build.html"
    html_path.write_text(html, encoding="utf-8")
    with sync_playwright() as playwright:
        browser = playwright.chromium.launch()
        page = browser.new_page()
        page.goto(html_path.as_uri())
        page.evaluate("document.fonts.ready")
        page.pdf(path=str(path), prefer_css_page_size=True, print_background=True, display_header_footer=with_footer,
                 header_template="<span></span>", footer_template=footer if with_footer else "<span></span>")
        browser.close()
    html_path.unlink()

def render(pages):
    cover_html, body_html = page_html(pages)
    cover_path, body_path = manual / "_cover.pdf", manual / "_body.pdf"
    pdf_of(cover_html, cover_path, False)
    pdf_of(body_html, body_path, True)
    # Chromium leaves the page margins unpainted, so lay every body page over a full-page cream sheet (the UI's --cream-50).
    sheet_path = manual / "_sheet.pdf"
    sheet = canvas.Canvas(str(sheet_path), pagesize=A4)
    sheet.setFillColorRGB(0xfc / 255, 0xf8 / 255, 0xf4 / 255); sheet.rect(0, 0, *A4, stroke=0, fill=1); sheet.save()
    writer = PdfWriter()
    for pdf_page in PdfReader(cover_path).pages: writer.add_page(pdf_page)
    for pdf_page in PdfReader(body_path).pages:
        underlay = PdfReader(sheet_path).pages[0]
        underlay.merge_page(pdf_page)
        writer.add_page(underlay)
    sheet_path.unlink()
    writer.add_metadata({"/Title": "Free Space User Manual", "/Author": "Free Space project"})
    with open(output, "wb") as handle: writer.write(handle)
    cover_path.unlink(); body_path.unlink()

def locate():
    found = {}
    with pdfplumber.open(output) as pdf:
        for index, pdf_page in enumerate(pdf.pages, start=1):
            if index <= 2: continue   # cover and contents
            text = pdf_page.extract_text() or ""
            for _, number, title in chapters:
                if title not in found and re.search(rf'^\s*{re.escape(number)}\s*{re.escape(title)}', text, re.M): found[title] = index - 1   # the footer numbers count from the contents page
    return found

render({})
render(locate())
print("pages:", len(pdfplumber.open(output).pages), "->", output)
