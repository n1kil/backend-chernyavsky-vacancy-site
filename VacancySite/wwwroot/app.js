async function loadVacancies() {
  const res = await fetch('/api/vacancies');
  const list = await res.json();
  const ul = document.getElementById('vacancies');
  ul.replaceChildren();
  for (const v of list) {
    const li = document.createElement('li');
    li.textContent = `${v.position} — ${v.company} (${v.salary})`;
    ul.appendChild(li);
  }
}
loadVacancies();