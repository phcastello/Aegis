// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

export interface MailLink { url: string; label: string }

// Sentinel notices carry Markdown links to Gmail threads. The chat shows them as one icon in
// the message footer, so the text keeps only what was said.
const link = String.raw`\[([^\]\r\n]{1,80})\]\(<?(https:\/\/mail\.google\.com\/mail\/[^\s<>()]+)>?\)`;
// Only links that close a line are taken: a link in the middle of a sentence is part of it.
const trailingLinks = new RegExp(`(?:[\\s·]*${link})+[\\s·]*$`);
const eachLink = new RegExp(link, 'g');

export function prepareMailLinks(content: string): { content: string; links: MailLink[] } {
  const links: MailLink[] = [];
  const lines = content.split('\n').map(line => line.replace(trailingLinks, run => {
    for (const [, label, url] of run.matchAll(eachLink))
      if (!links.some(known => known.url === url)) links.push({ url, label });
    return '';
  }));
  if (!links.length) return { content, links };
  // Older notices label every link "Abrir no Gmail": number them so a list can tell them apart.
  if (links.length > 1 && links.every(link => link.label === links[0].label))
    links.forEach((link, index) => { link.label = `E-mail ${index + 1}`; });
  return { content: lines.join('\n').replace(/\n{3,}/g, '\n\n').trim(), links };
}
