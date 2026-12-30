const params = new URLSearchParams(location.search);
const vacancyId = params.get('id');

function getToken() {
  return localStorage.getItem('token');
}

function authHeaders() {
  const t = getToken();
  return t ? { 'Authorization': 'Bearer ' + t } : {};
}

async function api(path, options = {}) {
  const res = await fetch(path, {
    ...options,
    headers: {
      'Content-Type': 'application/json',
      ...authHeaders(),
      ...(options.headers || {})
    }
  });
  if (res.status === 204) return null;
  const data = await res.json().catch(() => null);
  if (!res.ok) throw new Error(data?.error || `Ошибка ${res.status}`);
  return data;
}

function showMessage(text) {
  document.getElementById('message').textContent = text;
}

async function loadVacancy() {
  try {
    const v = await api(`/api/vacancies/${vacancyId}`);
    document.getElementById('vacancy-title').textContent = v.position;
    document.getElementById('vacancy-info').textContent =
      `${v.company} — ${v.salary} ₽, ${v.isOpen ? 'открыта' : 'закрыта'}`;
  } catch (e) {
    showMessage(e.message);
  }
}

async function loadApplications() {
  try {
    const list = await api(`/api/vacancies/${vacancyId}/applications`);
    const ul = document.getElementById('applications');
    ul.replaceChildren();
    for (const a of list) {
      const li = document.createElement('li');
      li.textContent = `${a.name} <${a.email}>: ${a.letter ?? ''}`;
      ul.appendChild(li);
    }
  } catch (e) {
    showMessage(e.message);
  }
}

function setupAuthUi() {
  const loggedIn = !!getToken();
  document.getElementById('application-form').hidden = !loggedIn;
  document.getElementById('login-hint').hidden = loggedIn;
}

document.getElementById('application-form').addEventListener('submit', async (e) => {
  e.preventDefault();
  try {
    await api(`/api/vacancies/${vacancyId}/applications`, {
      method: 'POST',
      body: JSON.stringify({
        name: document.getElementById('app-name').value,
        email: document.getElementById('app-email').value,
        letter: document.getElementById('app-letter').value
      })
    });
    e.target.reset();
    showMessage('');
    await loadApplications();
  } catch (err) {
    showMessage(err.message);
  }
});

setupAuthUi();
loadVacancy();
loadApplications();