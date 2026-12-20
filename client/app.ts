// The page's one script: each part finds its own elements (data-* the server
// renders) and does nothing where they are not.
import { startAdmin } from "./admin.ts";
import { startGalleries, startGalleriesOnce } from "./gallery.ts";
import { startHeader, startHeaderOnce } from "./header.ts";
import { startMine } from "./mine.ts";
import { onPage, startNav } from "./nav.ts";

startNav();
startHeaderOnce();
startGalleriesOnce();
onPage(() => {
  startHeader();
  startGalleries();
  startMine();
  startAdmin();
});
