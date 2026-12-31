import styles from "../css/menu.module.css"; // => menu.module.css
import { icon } from "./icon.js";

export function toggle() {
  icon(); // => icon
  format(1); // => format
  document.getElementById("menu").className = "card"; // => #menu, .card
  return styles.open; // => .open
}
