export interface MailLink { url: string; label: string }

// Sentinel notices carry Markdown links to Gmail threads. The chat shows them as one icon in
// the message footer, so the text keeps only what was said.
const mailLink = /\[([^\]\r\n]{1,80})\]\(<?(https:\/\/mail\.google\.com\/mail\/[^\s<>()]+)>?\)/g;

export function prepareMailLinks(content: string): { content: string; links: MailLink[] } {
  const links: MailLink[] = [];
  const text = content.replace(mailLink, (_match, label: string, url: string) => {
    if (!links.some(link => link.url === url)) links.push({ url, label });
    return '';
  });
  if (!links.length) return { content, links };
  // Older notices label every link "Abrir no Gmail": number them so a list can tell them apart.
  if (links.length > 1 && links.every(link => link.label === links[0].label))
    links.forEach((link, index) => { link.label = `E-mail ${index + 1}`; });
  const lines = text.split('\n').map(line => /^[\s·]*$/.test(line) ? '' : line.replace(/[\s·]+$/, ''));
  return { content: lines.join('\n').replace(/\n{3,}/g, '\n\n').trim(), links };
}
