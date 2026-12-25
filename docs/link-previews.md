# Link previews

Messages show a preview of their first link. The server fetches the page itself, so it needs outbound
HTTPS access to the sites people link; it never contacts private, loopback or link-local addresses, nor
ports other than 80 and 443, and it ignores proxy environment variables; a coordinator can send
them through its own SOCKS5 proxy instead (panel → Settings → Proxy). Previews are kept in the
`LinkPreviews` table for a day per address and their images next to the uploads, in
`<media>/<coordinator id>-link-previews`; ones no message shows are removed after two days.
